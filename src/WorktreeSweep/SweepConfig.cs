using System.Text.Json;

namespace WorktreeSweep;

/// <summary>Configuration read from ~/.config/wtsweep/config.json.</summary>
internal sealed class SweepConfig
{
    /// <summary>Folders where wtsweep looks for repositories.</summary>
    public List<string> Roots { get; set; } = [];

    /// <summary>Folders where agents create worktrees. wtsweep looks for leftover folders in them.</summary>
    public List<string> WorktreeDirs { get; set; } = [];

    /// <summary>Branches that wtsweep never removes. The default branch of origin is always included.</summary>
    public List<string> ProtectedBranches { get; set; } = ["master", "main", "develop", "production"];

    /// <summary>Glob patterns of untracked files that do not block a removal (build output).</summary>
    public List<string> UntrackedIgnore { get; set; } = [];

    /// <summary>Maximum depth of the repository search below each root.</summary>
    public int ScanDepth { get; set; } = 2;

    /// <summary>Minimum age, in hours, of a branch without a PR and without commits of its own.</summary>
    public double MinAgeHours { get; set; } = 24;

    public string GitPath { get; set; } = "git";

    public string GhPath { get; set; } = "gh";

    public List<string> GitHubHosts { get; set; } = ["github.com"];

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "wtsweep", "config.json");

    public static SweepConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            return new SweepConfig();
        }

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize(json, SweepJsonContext.Readable.SweepConfig) ?? new SweepConfig();
    }

    public string ToJson() => JsonSerializer.Serialize(this, SweepJsonContext.Readable.SweepConfig);

    /// <summary>Initial configuration for "config init". The user replaces the example folders.</summary>
    public static SweepConfig CreateTemplate()
    {
        var config = new SweepConfig();
        if (OperatingSystem.IsWindows())
        {
            config.Roots = ["~\\source\\repos"];
            config.WorktreeDirs = ["~\\source\\worktrees"];
        }
        else
        {
            config.Roots = ["~/projects"];
            config.WorktreeDirs = ["~/worktrees"];
        }

        return config;
    }

    /// <summary>Expands "~" and environment variables and returns the full path.</summary>
    public static string ExpandPath(string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        if (expanded == "~" || expanded.StartsWith("~/", StringComparison.Ordinal) || expanded.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            expanded = home + expanded[1..];
        }

        return Paths.Normalize(expanded);
    }
}
