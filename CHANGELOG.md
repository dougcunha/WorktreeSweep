# Changelog

All notable changes to this project are in this file. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).

## [0.3.0] - 2026-12-08

First public release.

### Added

- `wtsweep list`, `wtsweep clean` and `wtsweep clean --apply` to list and remove git worktrees and branches that stay behind after a merge.
- Decision by the PR state on GitHub (`gh`): merged and closed PRs, squash merges and any base branch.
- Safety checks: `git status` of each worktree, published submodule commits, minimum age of branches without a PR, and a second check of the branch commit and the status just before each removal.
- Detection of leftover worktree folders, with safe removal of symlinks and junctions.
- Support for worktrees of submodules and for worktrees registered by the other system (Windows/WSL).
- `--json` output for scripts and agents.
- `wtsweep config` and `wtsweep config init`.
- Agent skill in `skill/wtsweep/SKILL.md`.
- Native AOT binaries for Windows (`win-x64`) and Linux (`linux-x64`).

[0.3.0]: https://github.com/dougcunha/WorktreeSweep/releases/tag/v0.3.0
