---
name: wtsweep
description: Lists and cleans git worktrees and branches that agents left behind, with the wtsweep CLI. Use when the user asks to list, clean, delete or check worktrees, lost branches, merged branches or old worktree folders, in one repository or in all of them ("clean up worktrees", "which branches are already merged", "delete old worktrees", "limpar worktrees", "wtsweep").
---

# wtsweep

`wtsweep` analyzes the repositories of the machine and gives each worktree and each local branch 1 of 3 actions:

- **REMOVE**: the PR on GitHub is merged or closed and contains the branch commit, or the branch has no commits outside the protected branches of origin. The worktree has no changes that block.
- **REVIEW**: local changes, commits without a PR, `gh` failure or an unclear case. `wtsweep` never removes these items.
- **KEEP**: open PR, protected branch, locked worktree (`git worktree lock`) or a worktree of the other system (Windows/WSL).

## Procedure

0. If the `wtsweep` command is not on the PATH, use the full path: `~/.local/bin/wtsweep` (Linux/WSL) or `%USERPROFILE%\.local\bin\wtsweep.exe` (Windows).
1. Run `wtsweep list`. To analyze only the current repository, run `wtsweep list --repo .`.
2. Show the table to the user. Explain the REVIEW items with the text of the REASON column.
3. If the user wants to clean, run `wtsweep clean` (with the same options). This command shows the plan and removes nothing.
4. Examine the plan. If each item obeys the conditions of "Removal without approval", go to step 5. If not, tell the user how many items the command will remove and ask the user to approve the plan.
5. If the approval is necessary, continue only after an explicit "yes" from the user in this conversation. Then run `wtsweep clean --apply` with the same options.
6. Show the result. The ACTION column shows OK or FAILED for each item.

## Removal without approval

Do not ask for approval when all these conditions are true:

- The user asked for a cleanup, or a PR was merged in this conversation. After a merge, use `--repo` to clean only the repository of that PR.
- The REASON column of each item in the plan shows that its PR was merged ("PR #123 merged into master").
- The command does not use `--include-untracked`.

If the plan has 1 item with a different reason (closed PR, branch without commits, old folder), ask for approval of the full plan. `--apply` removes all the items of the plan, not only the merged items.

## Rules

- Never run `wtsweep clean --apply` without the approval of the user, unless the plan obeys "Removal without approval".
- Never remove a REVIEW item with direct git commands (`git worktree remove`, `git branch -D`, `rm -rf`). If the user wants to remove a REVIEW item, show the reason and ask for a confirmation for that item.
- If the reason is "untracked" and the files are build output, give the user 2 options:
  - Run with `--include-untracked` this time.
  - Add a pattern to `untrackedIgnore` in the configuration file (`wtsweep config` shows the path). Example: `"**/bin --disable-build-servers/"`.
- If the reason is "GitHub lookup failed", run `gh auth status` and show the error to the user.
- Each system analyzes only its own repositories. On Windows, `wtsweep` does not see the WSL repositories. In WSL, it does not see the Windows repositories. Tell this to the user when the user asks for a full cleanup.

## Useful options

| Option | Effect |
|---|---|
| `--repo <dir>` | Analyzes only this repository. Accepts a worktree or a submodule. |
| `--root <dir>` | Looks for repositories in this folder, instead of the folders of the configuration. |
| `--json` | JSON output, to read the `verdict`, `reason` and `changes` fields of each item. |
| `-v` | Shows the changes that block and the changes that `wtsweep` accepts. |
| `--include-untracked` | Untracked files do not block a removal. |
| `--min-age 2d` | Minimum age of a branch without a PR and without commits of its own. Default: 24h. |
| `--no-github` | Does not look up PRs on GitHub. More items stay in REVIEW. |

## Exit codes

- `0`: success.
- `1`: at least 1 repository with an error, or at least 1 removal that failed.
- `2`: incorrect usage or invalid configuration.
