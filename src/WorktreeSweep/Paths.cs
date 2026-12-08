using System.Text.RegularExpressions;

namespace WorktreeSweep;

internal static partial class Paths
{
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>
    /// True when the path belongs to the other system: "/home/..." seen from Windows,
    /// or "D:/..." seen from Linux. Such a worktree is alive on the other system.
    /// Git on Linux treats "D:/x" as a relative path and shows ".../.git/worktrees/wt/D:/x",
    /// so the Linux check looks for a drive letter in any part of the path.
    /// </summary>
    public static bool IsForeign(string path) =>
        OperatingSystem.IsWindows()
            ? path.StartsWith('/')
            : WindowsDrivePath().IsMatch(path);

    /// <summary>True when "child" is inside "parent" (or equal to it).</summary>
    public static bool IsUnder(string child, string parent)
    {
        if (Comparer.Equals(child, parent))
        {
            return true;
        }

        var prefix = parent.EndsWith(Path.DirectorySeparatorChar) ? parent : parent + Path.DirectorySeparatorChar;
        return child.StartsWith(prefix, Comparison);
    }

    /// <summary>Replaces the user folder with "~" to keep the report short.</summary>
    public static string Display(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return IsUnder(path, home) ? "~" + path[home.Length..].Replace('\\', '/') : path;
    }

    [GeneratedRegex(@"(?:^|/)[A-Za-z]:[\\/]")]
    private static partial Regex WindowsDrivePath();
}
