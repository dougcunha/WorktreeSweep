namespace WorktreeSweep;

/// <summary>Finds main repositories (a folder with .git as a directory) and their submodules.</summary>
internal static class RepoDiscovery
{
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", ".git", ".vs", ".idea", "packages", "artifacts", "TestResults",
    };

    public static List<string> FindRepositories(IEnumerable<string> roots, int maxDepth)
    {
        var repos = new List<string>();
        foreach (var root in roots)
        {
            if (Directory.Exists(root))
            {
                Walk(root, 0, maxDepth, repos);
            }
        }

        return repos.Distinct(Paths.Comparer).ToList();
    }

    private static void Walk(string dir, int depth, int maxDepth, List<string> repos)
    {
        var gitPath = Path.Combine(dir, ".git");
        if (Directory.Exists(gitPath))
        {
            repos.Add(Paths.Normalize(dir));
            return;
        }

        // A .git file marks a worktree or a submodule. Its main repository lists this path.
        if (File.Exists(gitPath) || depth >= maxDepth)
        {
            return;
        }

        IEnumerable<DirectoryInfo> children;
        try
        {
            children = new DirectoryInfo(dir).EnumerateDirectories();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return;
        }

        foreach (var child in children)
        {
            if (SkipNames.Contains(child.Name) || child.LinkTarget is not null || child.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            Walk(child.FullName, depth + 1, maxDepth, repos);
        }
    }

    /// <summary>
    /// Converts any path (repository, worktree or submodule) to the path of the repository
    /// that registers the worktrees.
    /// </summary>
    public static async Task<string?> ResolveRepositoryAsync(string path, string git)
    {
        var common = await ProcessRunner.RunAsync(git, ["-C", path, "rev-parse", "--path-format=absolute", "--git-common-dir"]);
        if (!common.Ok)
        {
            return null;
        }

        var commonDir = Paths.Normalize(common.StdOut.Trim());
        if (Path.GetFileName(commonDir) == ".git")
        {
            return Path.GetDirectoryName(commonDir);
        }

        // Submodule: the git dir is in .git/modules/<name>, and core.worktree points to the submodule folder.
        var worktree = await ProcessRunner.RunAsync(git, ["--git-dir", commonDir, "config", "core.worktree"]);
        if (worktree.Ok && worktree.StdOut.Trim().Length > 0)
        {
            return Paths.Normalize(Path.Combine(commonDir, worktree.StdOut.Trim()));
        }

        var top = await ProcessRunner.RunAsync(git, ["-C", path, "rev-parse", "--show-toplevel"]);
        return top.Ok ? Paths.Normalize(top.StdOut.Trim()) : null;
    }
}
