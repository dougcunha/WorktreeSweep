namespace WorktreeSweep;

/// <summary>
/// Looks for folders left behind by old worktrees in the worktree folders.
/// Only a folder without any regular file (only empty folders or links) gets "remove".
/// </summary>
internal static class LeftoverFinder
{
    private const int MaxDepth = 3;

    public static List<SweepItem> Find(IEnumerable<string> worktreeDirs, IReadOnlyCollection<string> knownPaths)
    {
        var known = knownPaths.Where(p => !Paths.IsForeign(p)).ToList();
        var items = new List<SweepItem>();
        foreach (var dir in worktreeDirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var child in SafeChildren(dir))
            {
                Visit(dir, child, 1, known, items);
            }
        }

        return items;
    }

    private static void Visit(string root, DirectoryInfo dir, int depth, List<string> known, List<SweepItem> items)
    {
        var path = Paths.Normalize(dir.FullName);
        if (known.Any(k => Paths.Comparer.Equals(k, path)))
        {
            return; // Registered worktree or repository.
        }

        if (dir.LinkTarget is not null || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return; // Never follow a link or a special folder (e.g. an on-demand OneDrive folder).
        }

        var gitPath = Path.Combine(path, ".git");
        if (File.Exists(gitPath) || Directory.Exists(gitPath))
        {
            items.Add(new SweepItem
            {
                Repo = root, Kind = ItemKind.LeftoverFolder, WorktreePath = path, Verdict = Verdict.Review,
                Reason = "the folder has .git, but no repository found registers this worktree",
            });
            return;
        }

        if (!SafeDelete.HasRegularFiles(path))
        {
            items.Add(new SweepItem
            {
                Repo = root, Kind = ItemKind.LeftoverFolder, WorktreePath = path, Verdict = Verdict.Remove,
                Reason = "folder of an old worktree without any file (only empty folders or links)",
            });
            return;
        }

        var containsKnown = known.Any(k => Paths.IsUnder(k, path));
        if (!containsKnown)
        {
            items.Add(new SweepItem
            {
                Repo = root, Kind = ItemKind.LeftoverFolder, WorktreePath = path, Verdict = Verdict.Review,
                Reason = "folder without .git that contains files",
            });
            return;
        }

        if (depth < MaxDepth)
        {
            foreach (var child in SafeChildren(path))
            {
                Visit(root, child, depth + 1, known, items);
            }
        }
    }

    private static IEnumerable<DirectoryInfo> SafeChildren(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateDirectories().ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }
}
