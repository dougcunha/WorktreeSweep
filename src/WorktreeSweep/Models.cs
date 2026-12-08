using System.Text.Json.Serialization;

namespace WorktreeSweep;

[JsonConverter(typeof(JsonStringEnumConverter<Verdict>))]
internal enum Verdict
{
    /// <summary>wtsweep removes the item with --apply.</summary>
    Remove,

    /// <summary>The user must look at the item. wtsweep does not remove it.</summary>
    Review,

    /// <summary>The item is in use or protected.</summary>
    Keep,
}

[JsonConverter(typeof(JsonStringEnumConverter<ItemKind>))]
internal enum ItemKind
{
    /// <summary>Local branch, with or without a worktree.</summary>
    Branch,

    /// <summary>Worktree with a detached HEAD (no branch).</summary>
    DetachedWorktree,

    /// <summary>Registered worktree whose folder does not exist.</summary>
    MissingWorktree,

    /// <summary>Folder left behind by an old worktree, without .git.</summary>
    LeftoverFolder,

    /// <summary>Main checkout of the repository on a branch that is not the default branch.</summary>
    MainCheckout,
}

internal sealed record PullRequestInfo(int Number, string State, string BaseRefName, string HeadRefOid, string? Url);

internal sealed class SweepItem
{
    public required string Repo { get; init; }

    public required ItemKind Kind { get; init; }

    public string? Branch { get; init; }

    public string? WorktreePath { get; init; }

    /// <summary>Commit of the branch at analysis time. --apply checks it again before the removal.</summary>
    public string? Tip { get; init; }

    public Verdict Verdict { get; set; }

    public string Reason { get; set; } = "";

    /// <summary>Changes that block the removal.</summary>
    public List<string> Changes { get; set; } = [];

    /// <summary>Changes that do not block the removal (published submodule commit, ignored build output).</summary>
    public List<string> IgnoredChanges { get; set; } = [];

    public PullRequestInfo? PullRequest { get; set; }

    /// <summary>Result of --apply.</summary>
    public string? Result { get; set; }

    public bool? Applied { get; set; }
}

internal sealed class SweepReport
{
    public List<SweepItem> Items { get; } = [];

    public List<string> Errors { get; } = [];

    public int RepositoriesScanned { get; set; }
}
