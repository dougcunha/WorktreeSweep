using Xunit;
using static WorktreeSweep.Tests.FakePrProvider;

namespace WorktreeSweep.Tests;

public sealed class AnalyzerTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private static SweepOptions Options(TimeSpan? minAge = null, bool includeUntracked = false, params string[] ignore) => new(
        "git",
        ["master", "main", "production"],
        ignore.Select(p => new Glob(p)).ToList(),
        includeUntracked,
        minAge ?? TimeSpan.Zero,
        ["github.com"]);

    private async Task<SweepReport> AnalyzeAsync(FakePrProvider prs, SweepOptions? options = null, params string[] worktreeDirs) =>
        await new Analyzer(options ?? Options(), prs).AnalyzeAsync([_sandbox.Main], worktreeDirs);

    private static SweepItem Item(SweepReport report, string branch) =>
        Assert.Single(report.Items, i => i.Branch == branch && i.Kind == ItemKind.Branch);

    private async Task ApplyAsync(SweepReport report, SweepOptions? options = null) =>
        await new Cleaner(options ?? Options()).ApplyAsync(report);

    [Fact]
    public async Task Merged_pr_and_clean_worktree_is_removed_by_apply()
    {
        var wt = _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider().Set("feat", Merged(10, _sandbox.Tip("feat")));

        var report = await AnalyzeAsync(prs);
        var item = Item(report, "feat");
        Assert.Equal(Verdict.Remove, item.Verdict);
        Assert.Contains("PR #10 merged into master", item.Reason);

        await ApplyAsync(report);
        Assert.True(item.Applied, item.Result);
        Assert.False(Directory.Exists(wt));
        Assert.False(_sandbox.BranchExists("feat"));
    }

    [Fact]
    public async Task Pr_merged_into_production_is_removed()
    {
        _sandbox.AddWorktree("hotfix/x", from: "origin/production");
        var prs = new FakePrProvider().Set("hotfix/x", Merged(11, _sandbox.Tip("hotfix/x"), "production"));

        var item = Item(await AnalyzeAsync(prs), "hotfix/x");
        Assert.Equal(Verdict.Remove, item.Verdict);
        Assert.Contains("production", item.Reason);
    }

    [Fact]
    public async Task Tip_older_than_pr_head_is_removed()
    {
        var wt = _sandbox.AddWorktree("feat");
        var oldTip = _sandbox.Tip("feat");
        var newer = _sandbox.Commit(wt, "b.txt", "b");
        GitSandbox.Git(wt, "reset", "--hard", oldTip);
        var prs = new FakePrProvider().Set("feat", Merged(12, newer));

        Assert.Equal(Verdict.Remove, Item(await AnalyzeAsync(prs), "feat").Verdict);
    }

    [Fact]
    public async Task Local_commit_after_pr_head_is_review()
    {
        var wt = _sandbox.AddWorktree("feat");
        var prHead = _sandbox.Tip("feat");
        _sandbox.Commit(wt, "late.txt", "late");
        var prs = new FakePrProvider().Set("feat", Merged(13, prHead));

        var item = Item(await AnalyzeAsync(prs), "feat");
        Assert.Equal(Verdict.Review, item.Verdict);
        Assert.Contains("commits that are not in PR #13", item.Reason);
    }

    [Fact]
    public async Task Pr_head_missing_locally_is_review()
    {
        _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider().Set("feat", Merged(14, new string('a', 40)));

        var item = Item(await AnalyzeAsync(prs), "feat");
        Assert.Equal(Verdict.Review, item.Verdict);
        Assert.Contains("git fetch", item.Reason);
    }

    [Fact]
    public async Task Closed_pr_with_same_tip_is_removed_with_distinct_reason()
    {
        _sandbox.AddWorktree("test/x");
        var prs = new FakePrProvider().Set("test/x", Closed(15, _sandbox.Tip("test/x")));

        var item = Item(await AnalyzeAsync(prs), "test/x");
        Assert.Equal(Verdict.Remove, item.Verdict);
        Assert.Contains("closed without merge", item.Reason);
        Assert.Contains("refs/pull/15/head", item.Reason);
    }

    [Fact]
    public async Task Open_pr_is_kept()
    {
        _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider().Set("feat", Open(16, _sandbox.Tip("feat")), Merged(9, _sandbox.Tip("feat")));

        Assert.Equal(Verdict.Keep, Item(await AnalyzeAsync(prs), "feat").Verdict);
    }

    [Fact]
    public async Task Gh_failure_with_own_commits_is_review_and_never_treated_as_no_pr()
    {
        _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider().Fail("feat", "HTTP 401");

        var item = Item(await AnalyzeAsync(prs), "feat");
        Assert.Equal(Verdict.Review, item.Verdict);
        Assert.Contains("GitHub lookup failed: HTTP 401", item.Reason);
    }

    [Fact]
    public async Task No_pr_and_own_commits_is_review()
    {
        _sandbox.AddWorktree("feat");

        var item = Item(await AnalyzeAsync(new FakePrProvider()), "feat");
        Assert.Equal(Verdict.Review, item.Verdict);
        Assert.Contains("1 commit(s) without a PR", item.Reason);
    }

    [Fact]
    public async Task No_pr_and_no_own_commits_respects_min_age()
    {
        _sandbox.AddWorktree("fresh", commit: false);

        var young = Item(await AnalyzeAsync(new FakePrProvider(), Options(TimeSpan.FromHours(1))), "fresh");
        Assert.Equal(Verdict.Keep, young.Verdict);

        var old = Item(await AnalyzeAsync(new FakePrProvider(), Options(TimeSpan.Zero)), "fresh");
        Assert.Equal(Verdict.Remove, old.Verdict);
        Assert.Contains("no commits outside origin/master", old.Reason);
    }

    [Fact]
    public async Task Tracked_change_blocks_removal()
    {
        var wt = _sandbox.AddWorktree("feat");
        File.AppendAllText(Path.Combine(wt, "README.md"), "change\n");
        var prs = new FakePrProvider().Set("feat", Merged(17, _sandbox.Tip("feat")));

        var report = await AnalyzeAsync(prs);
        var item = Item(report, "feat");
        Assert.Equal(Verdict.Review, item.Verdict);
        Assert.Contains("README.md", item.Reason);

        await ApplyAsync(report);
        Assert.Null(item.Applied);
        Assert.True(Directory.Exists(wt));
    }

    [Fact]
    public async Task Untracked_file_blocks_unless_ignored_or_included()
    {
        var wt = _sandbox.AddWorktree("feat");
        // The Proj folder is tracked; git shows the new folder as "Proj/junk/", like real build output.
        Directory.CreateDirectory(Path.Combine(wt, "Proj"));
        _sandbox.Commit(wt, Path.Combine("Proj", "app.cs"), "app");
        Directory.CreateDirectory(Path.Combine(wt, "Proj", "junk"));
        File.WriteAllText(Path.Combine(wt, "Proj", "junk", "x.dll"), "x");
        var prs = new FakePrProvider().Set("feat", Merged(18, _sandbox.Tip("feat")));

        Assert.Equal(Verdict.Review, Item(await AnalyzeAsync(prs), "feat").Verdict);
        Assert.Equal(Verdict.Remove, Item(await AnalyzeAsync(prs, Options(ignore: "**/junk/")), "feat").Verdict);
        Assert.Equal(Verdict.Remove, Item(await AnalyzeAsync(prs, Options(includeUntracked: true)), "feat").Verdict);
    }

    [Fact]
    public async Task Main_checkout_on_feature_branch_is_review_and_never_removed()
    {
        GitSandbox.Git(_sandbox.Main, "checkout", "-b", "chore/x");
        _sandbox.Commit(_sandbox.Main, "c.txt", "c");
        var prs = new FakePrProvider().Set("chore/x", Merged(19, _sandbox.Tip("chore/x")));

        var report = await AnalyzeAsync(prs);
        var item = Assert.Single(report.Items, i => i.Branch == "chore/x");
        Assert.Equal(ItemKind.MainCheckout, item.Kind);
        Assert.Equal(Verdict.Review, item.Verdict);

        await ApplyAsync(report);
        Assert.True(_sandbox.BranchExists("chore/x"));
    }

    [Fact]
    public async Task Locked_worktree_is_kept()
    {
        var wt = _sandbox.AddWorktree("feat");
        GitSandbox.Git(_sandbox.Main, "worktree", "lock", wt);
        var prs = new FakePrProvider().Set("feat", Merged(20, _sandbox.Tip("feat")));

        Assert.Equal(Verdict.Keep, Item(await AnalyzeAsync(prs), "feat").Verdict);
    }

    [Fact]
    public async Task Branch_without_worktree_is_removed()
    {
        _sandbox.AddWorktree("feat");
        GitSandbox.Git(_sandbox.Main, "worktree", "remove", Path.Combine(_sandbox.Root, "wt-feat"));
        var prs = new FakePrProvider().Set("feat", Merged(21, _sandbox.Tip("feat")));

        var report = await AnalyzeAsync(prs);
        var item = Item(report, "feat");
        Assert.Null(item.WorktreePath);
        Assert.Equal(Verdict.Remove, item.Verdict);

        await ApplyAsync(report);
        Assert.Equal("branch removed", item.Result);
        Assert.False(_sandbox.BranchExists("feat"));
    }

    [Fact]
    public async Task Apply_skips_branch_that_moved_after_analysis()
    {
        var wt = _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider().Set("feat", Merged(22, _sandbox.Tip("feat")));
        var report = await AnalyzeAsync(prs);

        _sandbox.Commit(wt, "new.txt", "new");
        await ApplyAsync(report);

        var item = Item(report, "feat");
        Assert.False(item.Applied);
        Assert.Contains("got new commits", item.Result);
        Assert.True(Directory.Exists(wt));
    }

    [Fact]
    public async Task Apply_skips_worktree_that_got_new_changes_after_analysis()
    {
        var wt = _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider().Set("feat", Merged(23, _sandbox.Tip("feat")));
        var report = await AnalyzeAsync(prs);

        File.WriteAllText(Path.Combine(wt, "work.txt"), "must not be lost");
        await ApplyAsync(report);

        Assert.False(Item(report, "feat").Applied);
        Assert.True(File.Exists(Path.Combine(wt, "work.txt")));
    }

    [Fact]
    public async Task Missing_worktree_is_pruned_and_branch_is_evaluated()
    {
        var wt = _sandbox.AddWorktree("feat");
        Directory.Delete(wt, recursive: true);
        var prs = new FakePrProvider().Set("feat", Merged(24, _sandbox.Tip("feat")));

        var report = await AnalyzeAsync(prs);
        var missing = Assert.Single(report.Items, i => i.Kind == ItemKind.MissingWorktree);
        Assert.Equal(Verdict.Remove, missing.Verdict);
        Assert.Equal(Verdict.Remove, Item(report, "feat").Verdict);

        await ApplyAsync(report);
        Assert.True(missing.Applied, missing.Result);
        Assert.False(_sandbox.BranchExists("feat"));
        Assert.DoesNotContain("wt-feat", GitSandbox.Git(_sandbox.Main, "worktree", "list"));
    }

    [Fact]
    public async Task Missing_worktree_from_other_system_is_kept()
    {
        var wt = _sandbox.AddWorktree("feat");
        var foreign = OperatingSystem.IsWindows() ? "/home/other/wt-feat" : "D:/Projects/wt-feat";
        var admin = Directory.GetDirectories(Path.Combine(_sandbox.Main, ".git", "worktrees")).Single();
        File.WriteAllText(Path.Combine(admin, "gitdir"), foreign + "/.git\n");
        Directory.Delete(wt, recursive: true);
        var prs = new FakePrProvider().Set("feat", Merged(25, _sandbox.Tip("feat")));

        var report = await AnalyzeAsync(prs);
        Assert.Equal(Verdict.Keep, Assert.Single(report.Items, i => i.Kind == ItemKind.MissingWorktree).Verdict);
        Assert.Equal(Verdict.Keep, Item(report, "feat").Verdict);

        await ApplyAsync(report);
        Assert.True(Directory.Exists(admin));
        Assert.True(_sandbox.BranchExists("feat"));
    }

    [Fact]
    public async Task Detached_worktree_on_published_commit_is_removed()
    {
        var path = Path.Combine(_sandbox.Root, "wt-detached");
        GitSandbox.Git(_sandbox.Main, "worktree", "add", "--detach", path, "origin/master");

        var report = await AnalyzeAsync(new FakePrProvider());
        var item = Assert.Single(report.Items, i => i.Kind == ItemKind.DetachedWorktree);
        Assert.Equal(Verdict.Remove, item.Verdict);

        await ApplyAsync(report);
        Assert.True(item.Applied, item.Result);
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public async Task Protected_branch_is_never_listed_for_removal()
    {
        GitSandbox.Git(_sandbox.Main, "branch", "production", "origin/production");

        var report = await AnalyzeAsync(new FakePrProvider());
        Assert.DoesNotContain(report.Items, i => i.Branch is "production" or "master");
    }

    [Fact]
    public async Task Non_github_origin_with_own_commits_is_review()
    {
        GitSandbox.Git(_sandbox.Main, "config", "remote.origin.url", "https://gitlab.example.com/acme/app.git");
        GitSandbox.Git(_sandbox.Main, "config", $"url.{_sandbox.Origin}.insteadOf", "https://gitlab.example.com/acme/app.git");
        _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider();

        var item = Item(await AnalyzeAsync(prs), "feat");
        Assert.Equal(Verdict.Review, item.Verdict);
        Assert.Contains("not on GitHub", item.Reason);
        Assert.Empty(prs.Queries);
    }
}
