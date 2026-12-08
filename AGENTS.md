# Instructions for agents

This file tells AI agents how to work in this repository. Read it before you change code, documentation or the release.

## Project

`wtsweep` is a .NET 11 CLI that lists and removes git worktrees and branches that stay behind after a merge. It is compiled with Native AOT for Windows (`win-x64`) and Linux (`linux-x64`).

| Path | Content |
|---|---|
| `src/WorktreeSweep` | The CLI. `Analyzer` classifies, `Cleaner` removes, `GitRepository` runs git, `Program.cs` parses the arguments. |
| `tests/WorktreeSweep.Tests` | xUnit v3 tests on Microsoft Testing Platform. |
| `skill/wtsweep/SKILL.md` | Skill that teaches agents to use the CLI. |
| `.github/workflows/ci.yml` | Tests and AOT build on Windows and Linux for each push and PR. |
| `.github/workflows/release.yml` | Release build, triggered by a `v*` tag. |

## Language

- Write everything in English: code, comments, CLI messages, help text, tests, documentation, commit messages and release notes.
- Do not add text in other languages, also not in test data.

## Build and test

```bash
dotnet build
dotnet test
dotnet publish src/WorktreeSweep -c Release -r win-x64 -o artifacts/win-x64      # on Windows
dotnet publish src/WorktreeSweep -c Release -r linux-x64 -o artifacts/linux-x64  # on Linux
```

- Run `dotnet test` before each commit. All tests must pass.
- Native AOT cannot compile for one system from another. Build the Windows binary on Windows and the Linux binary on Linux.
- In WSL, do not build in a folder on a Windows drive (`/mnt/c`, `/mnt/d`) that Windows also builds. The `obj/` folders conflict. Copy the source to a Linux folder first.
- Warnings are errors (`TreatWarningsAsErrors`). Fix the cause of a warning; do not suppress it.

## Rules for code

- **Native AOT:** do not use reflection-based JSON. Add each new serialized type to `SweepJsonContext` (`src/WorktreeSweep/SweepJsonContext.cs`). Use `[GeneratedRegex]` for regular expressions. After a change, run `dotnet publish` and confirm that it shows no `IL` warnings.
- **Safety first:** `wtsweep` deletes data. A change must never make a removal less safe:
  - A failure or an unclear case must give `Review`, never `Remove`.
  - A `gh` error is never the same as "no PR".
  - `Cleaner` must check the branch commit and the `git status` again just before each removal.
  - Remove links (symlinks and junctions) as links. Never follow a link when you delete.
  - Never run `git worktree prune`: it also removes the entries of the other system (Windows/WSL).
- **Tests:** add a test for each new rule or bug fix. Use `GitSandbox` (temporary repositories with a local origin that looks like GitHub) and `FakePrProvider`. Tests that remove data must prove that data outside the target stays (see the sentinel files in `FileSystemSafetyTests`).
- **Never run `wtsweep clean --apply` on real repositories** while you develop or test. Use the temporary repositories of the tests. On real repositories, run only `wtsweep list` or `wtsweep clean` (without `--apply`), unless the user approves the plan.
- Keep `README.md` and `skill/wtsweep/SKILL.md` in step with the CLI. A change to an option, an action or a message must also change these files.

## Release

1. Increase `<Version>` in `src/WorktreeSweep/WorktreeSweep.csproj`. Use [Semantic Versioning](https://semver.org/).
2. Add the new version to `CHANGELOG.md`, in the [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format, with the date and the link at the end of the file.
3. Commit, push to `main` and wait until the CI passes.
4. Create and push the tag. The tag must be equal to `<Version>` with a `v` prefix:

   ```bash
   git tag -a v0.4.0 -m v0.4.0
   git push origin v0.4.0
   ```

5. The `Release` workflow then:
   - Stops if the tag is not equal to `<Version>`.
   - Runs the tests on Windows and Linux.
   - Builds the Native AOT binaries.
   - Packages `wtsweep-<version>-win-x64.zip` and `wtsweep-<version>-linux-x64.tar.gz`, each with the binary, `README.md` and `LICENSE`.
   - Runs each packaged binary with `--version`.
   - Publishes the GitHub release with `SHA256SUMS.txt`.
6. Check the release:
   - Download the files with `gh release download v<version>`.
   - Check the checksums (`sha256sum -c SHA256SUMS.txt`).
   - Run each binary with `--version`. The version must show the commit of the tag.
7. Replace the generated release notes with notes in English (`gh release edit v<version> --notes-file <file>`): highlights, downloads and a quick start.

Do not create a tag, push a tag or publish a release without the approval of the user.
