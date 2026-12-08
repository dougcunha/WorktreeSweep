namespace WorktreeSweep;

/// <summary>
/// Removes the items marked "remove". Before each removal, the cleaner checks the branch commit
/// and the git status again, because "git worktree remove --force" deletes changes without a prompt.
/// </summary>
internal sealed class Cleaner(SweepOptions options)
{
    public async Task ApplyAsync(SweepReport report, CancellationToken ct = default)
    {
        var targets = report.Items.Where(i => i.Verdict == Verdict.Remove).ToList();

        // First the entries without a folder, to release their branches.
        foreach (var item in targets.Where(i => i.Kind == ItemKind.MissingWorktree))
        {
            await RunSafeAsync(item, () => PruneMissingAsync(item));
        }

        foreach (var group in targets.Where(i => i.Kind is ItemKind.Branch or ItemKind.DetachedWorktree).GroupBy(i => i.Repo, Paths.Comparer))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var item in group)
            {
                await RunSafeAsync(item, () => item.Kind == ItemKind.Branch ? RemoveBranchAsync(item) : RemoveDetachedAsync(item));
            }
        }

        foreach (var item in targets.Where(i => i.Kind == ItemKind.LeftoverFolder))
        {
            await RunSafeAsync(item, () => Task.FromResult(RemoveLeftover(item)));
        }
    }

    private static async Task RunSafeAsync(SweepItem item, Func<Task<string>> action)
    {
        try
        {
            item.Result = await action();
            item.Applied = true;
        }
        catch (Exception ex) when (ex is SkipException or GitException or IOException or UnauthorizedAccessException)
        {
            item.Result = ex is SkipException ? $"skipped: {ex.Message}" : $"failed: {ex.Message}";
            item.Applied = false;
        }
    }

    private async Task<string> RemoveBranchAsync(SweepItem item)
    {
        var repo = new GitRepository(item.Repo, options.GitPath);
        var tip = await repo.ResolveAsync($"refs/heads/{item.Branch}");
        if (tip is null)
        {
            throw new SkipException("the branch does not exist anymore");
        }

        if (tip != item.Tip)
        {
            throw new SkipException("the branch got new commits after the analysis");
        }

        var removedWorktree = false;
        if (item.WorktreePath is not null && Directory.Exists(item.WorktreePath))
        {
            await EnsureStillCleanAsync(repo, item);
            await RemoveWorktreeAsync(repo, item.WorktreePath);
            removedWorktree = true;
        }

        var delete = await repo.RunAsync("branch", "-D", item.Branch!);
        if (!delete.Ok)
        {
            throw new GitException($"git branch -D failed: {delete.ErrorLine}");
        }

        return removedWorktree ? "worktree and branch removed" : "branch removed";
    }

    private async Task<string> RemoveDetachedAsync(SweepItem item)
    {
        var repo = new GitRepository(item.Repo, options.GitPath);
        if (!Directory.Exists(item.WorktreePath))
        {
            throw new SkipException("the worktree folder does not exist anymore");
        }

        var head = await repo.RunInAsync(item.WorktreePath!, "rev-parse", "HEAD");
        if (!head.Ok || head.StdOut.Trim() != item.Tip)
        {
            throw new SkipException("the worktree HEAD changed after the analysis");
        }

        await EnsureStillCleanAsync(repo, item);
        await RemoveWorktreeAsync(repo, item.WorktreePath!);
        return "worktree removed";
    }

    private async Task EnsureStillCleanAsync(GitRepository repo, SweepItem item)
    {
        var status = await repo.GetStatusAsync(item.WorktreePath!, options.StatusRules);
        if (status.Error is not null)
        {
            throw new SkipException(status.Error);
        }

        if (status.Blocking.Count > 0)
        {
            throw new SkipException($"new local changes: {Analyzer.Summarize(status.Blocking)}");
        }
    }

    private static async Task RemoveWorktreeAsync(GitRepository repo, string path)
    {
        // --force is necessary for worktrees with submodules and for the files that the analysis accepted.
        var remove = await repo.RunAsync("worktree", "remove", "--force", path);
        if (!remove.Ok)
        {
            throw new GitException($"git worktree remove failed: {remove.ErrorLine}");
        }

        // Git can leave empty folders or untracked links behind.
        if (Directory.Exists(path))
        {
            if (SafeDelete.HasRegularFiles(path))
            {
                throw new GitException($"git removed the entry, but the folder still has files: {path}");
            }

            SafeDelete.DeleteEmptyTree(path);
        }
    }

    private async Task<string> PruneMissingAsync(SweepItem item)
    {
        if (Directory.Exists(item.WorktreePath))
        {
            throw new SkipException("the worktree folder exists again");
        }

        // Removes only the entry of this worktree. "git worktree prune" would also remove the entries of the other system.
        var repo = new GitRepository(item.Repo, options.GitPath);
        var commonDir = await repo.GetCommonDirAsync();
        var adminRoot = Path.Combine(commonDir, "worktrees");
        if (!Directory.Exists(adminRoot))
        {
            throw new SkipException("the worktree entry does not exist anymore");
        }

        var expected = Paths.Normalize(Path.Combine(item.WorktreePath!, ".git"));
        foreach (var admin in Directory.EnumerateDirectories(adminRoot))
        {
            var gitdirFile = Path.Combine(admin, "gitdir");
            if (!File.Exists(gitdirFile))
            {
                continue;
            }

            var target = File.ReadAllText(gitdirFile).Trim();
            if (Paths.IsForeign(target) || !Paths.Comparer.Equals(Paths.Normalize(target), expected))
            {
                continue;
            }

            Directory.Delete(admin, recursive: true);
            return "worktree entry removed";
        }

        throw new SkipException("the worktree entry was not found");
    }

    private static string RemoveLeftover(SweepItem item)
    {
        if (!Directory.Exists(item.WorktreePath))
        {
            throw new SkipException("the folder does not exist anymore");
        }

        if (SafeDelete.HasRegularFiles(item.WorktreePath!))
        {
            throw new SkipException("the folder has files now");
        }

        SafeDelete.DeleteEmptyTree(item.WorktreePath!);
        return "folder removed";
    }
}

internal sealed class SkipException(string message) : Exception(message);
