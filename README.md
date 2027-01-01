# WorktreeSweep (`wtsweep`)

[![CI](https://github.com/dougcunha/WorktreeSweep/actions/workflows/ci.yml/badge.svg)](https://github.com/dougcunha/WorktreeSweep/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/dougcunha/WorktreeSweep)](https://github.com/dougcunha/WorktreeSweep/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![.NET 11](https://img.shields.io/badge/.NET-11-512BD4)
![Native AOT](https://img.shields.io/badge/Native%20AOT-Windows%20%7C%20Linux-informational)

`wtsweep` lists and removes git worktrees and branches that stay behind after a merge. It is made for machines where AI agents (Claude Code, Codex and others) create worktrees in parallel. It is 1 native executable for Windows and Linux, with no .NET runtime required.

```text
$ wtsweep clean
ACTION  REPOSITORY   BRANCH             WORKTREE                REASON
REMOVE  web-app      fix/login-timeout  ~/worktrees/web-app-12  PR #1147 merged into main
REMOVE  api          hotfix/null-shift  ~/worktrees/api-hotfix  PR #435 merged into production
REMOVE  ~/worktrees  -                  ~/worktrees/old-agent   folder of an old worktree without any file (only empty folders or links)

42 repositories scanned: 3 to remove, 2 to review, 0 to keep.
Nothing was removed. Run "wtsweep clean --apply" to remove the 3 items above.
```

## Contents

- [The problem](#the-problem)
- [Installation](#installation)
- [Usage](#usage)
- [How wtsweep decides](#how-wtsweep-decides)
- [Safety](#safety)
- [Configuration](#configuration)
- [Agent skill](#agent-skill)
- [Development](#development)
- [License](#license)

## The problem

Each agent creates worktrees in a different folder, with different names. After the merge, the worktrees and the branches stay on the machine. To clean them by hand, you must:

1. Find each worktree in each repository.
2. Check if the PR of the branch is merged, also when the merge was a squash or went into another base branch.
3. Check if the worktree has changes that are not saved.
4. Remove the worktree and the branch.

`wtsweep` does these 4 steps in all repositories at once. The default command only shows the plan. It removes items only with `--apply`.

## Installation

### Download a release

Each [release](https://github.com/dougcunha/WorktreeSweep/releases/latest) has a native binary for Windows (`win-x64`) and Linux (`linux-x64`), and a `SHA256SUMS.txt` file. You need `git` and an authenticated [`gh`](https://cli.github.com/) (`gh auth status`) to run `wtsweep`.

```powershell
# Windows
gh release download --repo dougcunha/WorktreeSweep --pattern "*win-x64.zip"
Expand-Archive wtsweep-*-win-x64.zip -DestinationPath wtsweep
copy wtsweep\wtsweep.exe $env:USERPROFILE\.local\bin\
wtsweep config init
```

```bash
# Linux
gh release download --repo dougcunha/WorktreeSweep --pattern "*linux-x64.tar.gz"
tar -xzf wtsweep-*-linux-x64.tar.gz
install -m 755 wtsweep-*-linux-x64/wtsweep ~/.local/bin/wtsweep
wtsweep config init
```

The Linux binary is built on the GitHub `ubuntu-latest` runner and needs a glibc of the same version or newer. If it does not start on your distribution, build from source.

### Build from source

`wtsweep` is compiled with Native AOT. Native AOT cannot compile for one system from another, so you compile on the system where you use it.

#### Requirements

| For | Windows | Linux |
|---|---|---|
| Build | .NET SDK 11 and Visual Studio with the "Desktop development with C++" workload | .NET SDK 11, `clang` and `zlib1g-dev` |
| Run | `git` and an authenticated [`gh`](https://cli.github.com/) (`gh auth status`) | `git` and an authenticated `gh` |

#### Windows

```powershell
git clone https://github.com/dougcunha/WorktreeSweep.git
cd WorktreeSweep
dotnet publish src/WorktreeSweep -c Release -r win-x64 -o artifacts/win-x64
copy artifacts\win-x64\wtsweep.exe $env:USERPROFILE\.local\bin\
wtsweep config init
```

#### Linux

```bash
sudo apt install clang zlib1g-dev
git clone https://github.com/dougcunha/WorktreeSweep.git
cd WorktreeSweep
dotnet publish src/WorktreeSweep -c Release -r linux-x64 -o artifacts/linux-x64
install -m 755 artifacts/linux-x64/wtsweep ~/.local/bin/wtsweep
wtsweep config init
```

The folder `~/.local/bin` must be on the PATH.

> **WSL:** install one copy on Windows and another in WSL. Each copy analyzes only the repositories of its own system. If the source code is on a Windows drive (`/mnt/c`, `/mnt/d`), copy it to a Linux folder before you compile. This keeps the `obj/` folders of Windows and Linux apart.

After `config init`, edit the configuration file and put your folders in `roots` and `worktreeDirs`. See [Configuration](#configuration).

## Usage

```bash
wtsweep list                     # all items, with the action for each one
wtsweep list --repo .            # only the current repository (accepts a worktree or a submodule)
wtsweep clean                    # only the REMOVE items; removes nothing
wtsweep clean --apply            # removes the REMOVE items
wtsweep list --json              # JSON output, for scripts and agents
wtsweep list -v                  # shows the changes that block and the changes that wtsweep accepts
wtsweep config                   # shows the configuration file and the current values
```

| Option | Effect |
|---|---|
| `--root <dir>` | Looks for repositories in this folder, instead of `roots`. Repeatable. |
| `--repo <dir>` | Analyzes only this repository. Repeatable. |
| `--worktree-dir <dir>` | Looks for leftover folders in this folder, instead of `worktreeDirs`. Repeatable. |
| `--include-untracked` | Untracked files do not block a removal. |
| `--min-age <time>` | Minimum age of a branch without a PR and without commits of its own. Examples: `0`, `30m`, `12h`, `2d`. Default: `24h`. |
| `--no-github` | Does not look up PRs. The decision uses only local git. |
| `--json` | JSON output. |
| `-v`, `--verbose` | Shows the details of the changes. |
| `--config <file>` | Uses another configuration file. |

### Exit codes

| Code | Meaning |
|---|---|
| `0` | Success. |
| `1` | At least 1 repository with an error, or at least 1 removal that failed. |
| `2` | Incorrect usage or invalid configuration. |

## How wtsweep decides

Each item gets 1 of 3 actions:

- **REMOVE**: `wtsweep` removes the item with `--apply`.
- **REVIEW**: you must look at the item. `wtsweep` never removes these items.
- **KEEP**: the item is in use or protected.

### Branches

For each local branch, with or without a worktree, `wtsweep` applies these rules, in this order:

1. **Open PR** on GitHub: KEEP.
2. **Merged PR** that contains the branch commit: REMOVE. The branch commit must be equal to the last commit of the PR, or an ancestor of it. The rule works with squash merges and with any base branch, because the decision uses the PR, not the git history.
3. **PR closed without merge** that contains the branch commit: REMOVE. The commits stay on GitHub in `refs/pull/<n>/head`.
4. **No PR**, and no commits outside the protected branches of origin: REMOVE, if the branch is older than 24 hours. A new agent branch looks the same, so a minimum age is necessary.
5. **All other cases**: REVIEW. Examples: commits after the PR, commits without a PR, `gh` failure, an origin that is not on GitHub.

### Worktree changes

Then `wtsweep` reads the `git status` of the worktree. A REMOVE item changes to REVIEW when the worktree has:

- A tracked file with a change.
- A conflict.
- An untracked file, except with `--include-untracked` or a pattern in `untrackedIgnore`.
- A submodule with modified files, or with a commit that is not on any remote.

A submodule that only points to another commit that is already published does not block.

### Leftover folders

In the `worktreeDirs` folders and in `<repo>/.claude/worktrees`, `wtsweep` looks for folders that are not registered worktrees:

- A folder without any regular file (only empty folders or links): REMOVE.
- A folder with files and without `.git`: REVIEW.

### What wtsweep never removes

- The main checkout of the repository. If it is not on the default branch, the item stays in REVIEW.
- A protected branch (`master`, `main`, `develop`, `production` and the default branch of origin).
- A locked worktree (`git worktree lock`).
- A worktree registered with a path of the other system (`/home/...` seen from Windows, `D:/...` seen from WSL).

## Safety

Before each removal, `--apply` checks again:

1. **The branch commit.** If the branch got a new commit after the analysis, the item is skipped.
2. **The `git status` of the worktree.** If a new change appeared, the item is skipped.

Then it runs `git worktree remove --force` and `git branch -D`.

- **Worktree without a folder:** `wtsweep` removes only the entry of that worktree. It does not run `git worktree prune`, because that command would also remove the entries of the other system.
- **Links:** `wtsweep` removes a symlink or a junction as a link. It never goes into the link target.
- **On-demand files:** OneDrive and Dropbox files that are only in the cloud count as files. A folder with these files is never treated as empty.

### Known limits

- `git worktree remove --force` also deletes the files in `.gitignore`, such as `bin/`, `obj/` and copies of `.env`.
- `clean --apply` runs the analysis again before the removal. If something changed after `clean`, the removed items can be different from the items you saw.
- `wtsweep` does not check unpublished local branches inside the submodules of a worktree. It checks only the commit that the submodule uses.
- The PR lookup works only with GitHub (also GitHub Enterprise, with `gitHubHosts`).

## Configuration

File: `~/.config/wtsweep/config.json` (on Windows: `%USERPROFILE%\.config\wtsweep\config.json`). The file accepts `//` comments and trailing commas.

```jsonc
{
  "roots": ["~/projects"],                       // where to look for repositories
  "worktreeDirs": ["~/worktrees"],               // where to look for folders of old worktrees
  "protectedBranches": ["master", "main", "develop", "production"],
  "untrackedIgnore": ["**/bin --disable-build-servers/"],
  "scanDepth": 2,
  "minAgeHours": 24,
  "gitPath": "git",
  "ghPath": "gh",
  "gitHubHosts": ["github.com"]
}
```

| Field | Default | Use |
|---|---|---|
| `roots` | — | Folders where `wtsweep` looks for repositories. |
| `worktreeDirs` | — | Folders where agents create worktrees. `wtsweep` looks for leftover folders in them. |
| `protectedBranches` | `master`, `main`, `develop`, `production` | Branches that `wtsweep` never removes. The default branch of origin is always included. |
| `untrackedIgnore` | `[]` | Glob patterns of untracked files that do not block (build output). `**` matches any path, `*` matches a name. |
| `scanDepth` | `2` | How many levels the search goes below each root. |
| `minAgeHours` | `24` | Minimum age of a branch without a PR and without commits of its own. |
| `gitPath`, `ghPath` | `git`, `gh` | Path of the executables. Use the full path if the executable is not on the PATH. |
| `gitHubHosts` | `github.com` | Hosts that are treated as GitHub. |

### How wtsweep finds repositories

- It looks for folders with `.git` as a directory. When it finds a repository, it does not go deeper into that folder. It skips `node_modules`, `bin`, `obj`, `.vs`, `packages`, `artifacts` and links.
- It does not look for worktrees on the disk. It asks git in each repository (`git worktree list`). So it finds a worktree anywhere on the disk.
- It reads `.gitmodules` and also analyzes the initialized submodules.

## Agent skill

The file [`skill/wtsweep/SKILL.md`](skill/wtsweep/SKILL.md) teaches an agent to use `wtsweep`. The skill tells the agent to show the plan and to ask for your approval before `--apply`. The agent does not ask when the PR of each item in the plan is merged.

To use it with Claude Code, create a link to the skill folder:

```powershell
# Windows (junction, no administrator rights necessary)
cmd /c mklink /J "$env:USERPROFILE\.claude\skills\wtsweep" "$PWD\skill\wtsweep"
```

```bash
# Linux
ln -s "$PWD/skill/wtsweep" ~/.claude/skills/wtsweep
```

## Development

```bash
dotnet test
```

The tests create git repositories in a temporary folder, with a local origin that looks like GitHub, and use a fake PR provider. They also test submodules, junctions, symlinks and worktrees of the other system. The CI runs the tests and the AOT build on Windows and Linux.

Structure:

| Folder | Content |
|---|---|
| `src/WorktreeSweep` | The CLI. `Analyzer` classifies, `Cleaner` removes, `GitRepository` runs git. |
| `tests/WorktreeSweep.Tests` | Tests with xUnit v3 and Microsoft Testing Platform. |
| `skill/wtsweep` | Agent skill. |

Instructions for AI agents that work on this repository, including the release process, are in [`AGENTS.md`](AGENTS.md).

## License

[MIT](LICENSE)
