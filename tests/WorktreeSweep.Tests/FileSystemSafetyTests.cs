using Xunit;
using static WorktreeSweep.Tests.FakePrProvider;

namespace WorktreeSweep.Tests;

/// <summary>Tests of submodules, leftover folders and links: the cases where a bug deletes data.</summary>
public sealed class FileSystemSafetyTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private static SweepOptions Options(bool includeUntracked = false) =>
        new("git", ["master", "main", "production"], [], includeUntracked, TimeSpan.Zero, ["github.com"]);

    /// <summary>Creates a submodule repository with 2 published commits and returns the path of its origin.</summary>
    private string CreateSubmoduleOrigin(out string firstCommit, out string secondCommit)
    {
        var seed = Path.Combine(_sandbox.Root, "lib-seed");
        GitSandbox.Git(_sandbox.Root, "init", "-b", "master", seed);
        firstCommit = _sandbox.Commit(seed, "lib.txt", "v1");
        secondCommit = _sandbox.Commit(seed, "lib.txt", "v2");
        var origin = Path.Combine(_sandbox.Root, "lib.git");
        GitSandbox.Git(_sandbox.Root, "clone", "--bare", seed, origin);
        return origin;
    }

    private string AddWorktreeWithSubmodule(out string libInWorktree, out string secondCommit)
    {
        var libOrigin = CreateSubmoduleOrigin(out var first, out secondCommit);
        GitSandbox.Git(_sandbox.Main, "submodule", "add", libOrigin, "_lib");
        GitSandbox.Git(Path.Combine(_sandbox.Main, "_lib"), "checkout", first);
        GitSandbox.Git(_sandbox.Main, "add", ".");
        GitSandbox.Git(_sandbox.Main, "commit", "-m", "add submodule");
        GitSandbox.Git(_sandbox.Main, "push", "origin", "master");

        var wt = _sandbox.AddWorktree("feat");
        GitSandbox.Git(wt, "submodule", "update", "--init");
        libInWorktree = Path.Combine(wt, "_lib");
        return wt;
    }

    [Fact]
    public async Task Submodule_pointer_to_published_commit_does_not_block_and_apply_removes()
    {
        var wt = AddWorktreeWithSubmodule(out var lib, out var second);
        GitSandbox.Git(lib, "checkout", second);
        var prs = new FakePrProvider().Set("feat", Merged(30, _sandbox.Tip("feat")));

        var report = await new Analyzer(Options(), prs).AnalyzeAsync([_sandbox.Main], []);
        var item = Assert.Single(report.Items, i => i.Branch == "feat");
        Assert.Equal(Verdict.Remove, item.Verdict);
        Assert.Contains(item.IgnoredChanges, c => c.StartsWith("_lib", StringComparison.Ordinal));

        await new Cleaner(Options()).ApplyAsync(report);
        Assert.True(item.Applied, item.Result);
        Assert.False(Directory.Exists(wt));
    }

    [Fact]
    public async Task Submodule_commit_not_on_any_remote_blocks()
    {
        AddWorktreeWithSubmodule(out var lib, out _);
        _sandbox.Commit(lib, "local.txt", "local only");
        var prs = new FakePrProvider().Set("feat", Merged(31, _sandbox.Tip("feat")));

        var report = await new Analyzer(Options(), prs).AnalyzeAsync([_sandbox.Main], []);
        var item = Assert.Single(report.Items, i => i.Branch == "feat");
        Assert.Equal(Verdict.Review, item.Verdict);
        Assert.Contains("not on any remote", item.Reason);
    }

    [Fact]
    public async Task Submodule_with_modified_files_blocks()
    {
        AddWorktreeWithSubmodule(out var lib, out _);
        File.AppendAllText(Path.Combine(lib, "lib.txt"), "change\n");
        var prs = new FakePrProvider().Set("feat", Merged(32, _sandbox.Tip("feat")));

        var report = await new Analyzer(Options(), prs).AnalyzeAsync([_sandbox.Main], []);
        Assert.Equal(Verdict.Review, Assert.Single(report.Items, i => i.Branch == "feat").Verdict);
    }

    [Fact]
    public async Task Worktrees_of_a_submodule_are_found()
    {
        AddWorktreeWithSubmodule(out _, out _);
        var libMain = Path.Combine(_sandbox.Main, "_lib");
        var libWt = Path.Combine(_sandbox.Root, "wt-lib-hotfix");
        GitSandbox.Git(libMain, "worktree", "add", "-b", "hotfix/lib", libWt);

        var report = await new Analyzer(Options(), new FakePrProvider()).AnalyzeAsync([_sandbox.Main], []);
        var item = Assert.Single(report.Items, i => i.Branch == "hotfix/lib");
        Assert.Equal(Paths.Normalize(libMain), item.Repo);
    }

    [Fact]
    public async Task Leftover_folder_with_only_a_link_is_removed_and_link_target_survives()
    {
        var worktrees = Path.Combine(_sandbox.Root, "worktrees");
        var shell = Path.Combine(worktrees, "app", "agent-TASK-1");
        Directory.CreateDirectory(Path.Combine(shell, ".claude", "skills"));
        var target = Path.Combine(_sandbox.Root, "real-skills", "commit");
        Directory.CreateDirectory(target);
        var sentinel = Path.Combine(target, "SKILL.md");
        File.WriteAllText(sentinel, "do not delete");
        GitSandbox.CreateDirectoryLink(Path.Combine(shell, ".claude", "skills", "commit"), target);

        var report = await new Analyzer(Options(), new FakePrProvider()).AnalyzeAsync([_sandbox.Main], [worktrees]);
        var item = Assert.Single(report.Items, i => i.Kind == ItemKind.LeftoverFolder);
        Assert.Equal(Verdict.Remove, item.Verdict);
        Assert.Equal(Paths.Normalize(Path.Combine(worktrees, "app")), item.WorktreePath);

        await new Cleaner(Options()).ApplyAsync(report);
        Assert.True(item.Applied, item.Result);
        Assert.False(Directory.Exists(Path.Combine(worktrees, "app")));
        Assert.True(File.Exists(sentinel));
    }

    [Fact]
    public async Task Leftover_folder_with_a_file_is_review()
    {
        var worktrees = Path.Combine(_sandbox.Root, "worktrees");
        var shell = Path.Combine(worktrees, "app", "agent-TASK-2");
        Directory.CreateDirectory(shell);
        File.WriteAllText(Path.Combine(shell, "notes.md"), "x");

        var report = await new Analyzer(Options(), new FakePrProvider()).AnalyzeAsync([_sandbox.Main], [worktrees]);
        Assert.Equal(Verdict.Review, Assert.Single(report.Items, i => i.Kind == ItemKind.LeftoverFolder).Verdict);
    }

    [Fact]
    public async Task Registered_worktree_inside_worktree_dir_is_not_a_leftover()
    {
        var worktrees = Path.Combine(_sandbox.Root, "worktrees");
        var path = Path.Combine(worktrees, "app", "feat");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        GitSandbox.Git(_sandbox.Main, "worktree", "add", "-b", "feat", path, "origin/master");

        var report = await new Analyzer(Options(), new FakePrProvider()).AnalyzeAsync([_sandbox.Main], [worktrees]);
        Assert.DoesNotContain(report.Items, i => i.Kind == ItemKind.LeftoverFolder);
    }

    [Fact]
    public async Task Removing_a_worktree_with_an_untracked_link_keeps_the_link_target()
    {
        var wt = _sandbox.AddWorktree("feat");
        var target = Path.Combine(_sandbox.Root, "shared-data");
        Directory.CreateDirectory(target);
        var sentinel = Path.Combine(target, "important.txt");
        File.WriteAllText(sentinel, "do not delete");
        GitSandbox.CreateDirectoryLink(Path.Combine(wt, "data-link"), target);
        var prs = new FakePrProvider().Set("feat", Merged(33, _sandbox.Tip("feat")));

        var report = await new Analyzer(Options(includeUntracked: true), prs).AnalyzeAsync([_sandbox.Main], []);
        var item = Assert.Single(report.Items, i => i.Branch == "feat");
        Assert.Equal(Verdict.Remove, item.Verdict);

        await new Cleaner(Options(includeUntracked: true)).ApplyAsync(report);
        Assert.True(item.Applied, item.Result);
        Assert.False(Directory.Exists(wt));
        Assert.True(File.Exists(sentinel));
    }
}
