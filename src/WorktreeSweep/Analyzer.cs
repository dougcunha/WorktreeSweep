using System.Collections.Concurrent;
using System.Globalization;

namespace WorktreeSweep;

internal sealed record SweepOptions(
    string GitPath,
    IReadOnlyCollection<string> ProtectedBranches,
    IReadOnlyList<Glob> UntrackedIgnore,
    bool IncludeUntracked,
    TimeSpan MinAge,
    IReadOnlyCollection<string> GitHubHosts)
{
    public StatusRules StatusRules => new(UntrackedIgnore, IncludeUntracked);
}

/// <summary>Classifies worktrees, branches and leftover folders. Changes nothing.</summary>
internal sealed class Analyzer(SweepOptions options, IPullRequestProvider prs, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<SweepReport> AnalyzeAsync(
        IReadOnlyList<string> mainRepos,
        IReadOnlyList<string> worktreeDirs,
        CancellationToken ct = default)
    {
        var report = new SweepReport();

        // Submodules have worktrees too (e.g. app/_lib).
        var allRepos = new List<string>(mainRepos);
        foreach (var repo in mainRepos)
        {
            allRepos.AddRange(new GitRepository(repo, options.GitPath).GetSubmodulePaths());
        }

        allRepos = allRepos.Distinct(Paths.Comparer).ToList();
        report.RepositoriesScanned = allRepos.Count;

        var items = new ConcurrentBag<(int Order, SweepItem Item)>();
        var errors = new ConcurrentBag<string>();
        var knownPaths = new ConcurrentBag<string>(allRepos);

        var indexed = allRepos.Select((repo, index) => (repo, index));
        await Parallel.ForEachAsync(indexed, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (entry, token) =>
        {
            try
            {
                var repoItems = await AnalyzeRepositoryAsync(entry.repo, knownPaths, token);
                foreach (var item in repoItems)
                {
                    items.Add((entry.index, item));
                }
            }
            catch (GitException ex)
            {
                errors.Add($"{Paths.Display(entry.repo)}: {ex.Message}");
            }
        });

        report.Items.AddRange(items.OrderBy(x => x.Order).Select(x => x.Item));

        var autoDirs = allRepos.Select(r => Path.Combine(r, ".claude", "worktrees")).Where(Directory.Exists);
        var leftovers = LeftoverFinder.Find(worktreeDirs.Concat(autoDirs).Distinct(Paths.Comparer), knownPaths.ToList());
        report.Items.AddRange(leftovers);
        report.Errors.AddRange(errors.Order(StringComparer.Ordinal));
        return report;
    }

    internal async Task<List<SweepItem>> AnalyzeRepositoryAsync(string repoPath, ConcurrentBag<string> knownPaths, CancellationToken ct)
    {
        var repo = new GitRepository(repoPath, options.GitPath);
        var worktrees = await repo.GetWorktreesAsync();
        foreach (var wt in worktrees)
        {
            knownPaths.Add(SafeNormalize(wt.Path));
        }

        var branches = await repo.GetBranchesAsync();

        // Common case: only the main checkout and only protected branches. Nothing to analyze.
        if (worktrees.Count(w => !w.Bare) <= 1
            && worktrees.All(w => w.Branch is null || options.ProtectedBranches.Contains(w.Branch))
            && branches.All(b => options.ProtectedBranches.Contains(b.Name)))
        {
            return [];
        }

        var defaultBranch = await repo.GetDefaultBranchAsync();
        var protectedSet = new HashSet<string>(options.ProtectedBranches, StringComparer.Ordinal);
        if (defaultBranch is not null)
        {
            protectedSet.Add(defaultBranch);
        }

        var remoteProtected = new List<string>();
        foreach (var name in protectedSet.Order(StringComparer.Ordinal))
        {
            if (await repo.RefExistsAsync($"refs/remotes/origin/{name}"))
            {
                remoteProtected.Add($"refs/remotes/origin/{name}");
            }
        }

        var github = GitHubRepo.Parse(await repo.GetOriginUrlAsync(), options.GitHubHosts);
        var context = new RepoContext(repo, protectedSet, remoteProtected, github);
        var items = new List<SweepItem>();

        // Branch -> worktree that uses it. A worktree without a folder on this system does not count as a use.
        var checkedOut = new Dictionary<string, WorktreeEntry>(StringComparer.Ordinal);
        var foreignBranches = new HashSet<string>(StringComparer.Ordinal);

        foreach (var wt in worktrees)
        {
            if (wt.Bare)
            {
                continue;
            }

            if (wt.IsMain)
            {
                if (wt.Branch is not null)
                {
                    checkedOut[wt.Branch] = wt;
                    if (!protectedSet.Contains(wt.Branch))
                    {
                        items.Add(new SweepItem
                        {
                            Repo = repoPath, Kind = ItemKind.MainCheckout, Branch = wt.Branch, WorktreePath = SafeNormalize(wt.Path),
                            Verdict = Verdict.Review,
                            Reason = $"the main checkout is on branch {wt.Branch}, not on {defaultBranch ?? "master"}",
                        });
                    }
                }

                continue;
            }

            if (wt.Prunable)
            {
                var foreign = Paths.IsForeign(wt.Path);
                if (foreign && wt.Branch is not null)
                {
                    foreignBranches.Add(wt.Branch);
                }

                items.Add(new SweepItem
                {
                    Repo = repoPath, Kind = ItemKind.MissingWorktree, Branch = wt.Branch, WorktreePath = wt.Path,
                    Verdict = foreign ? Verdict.Keep : Verdict.Remove,
                    Reason = foreign
                        ? "worktree of the other system (Windows/WSL); clean it there"
                        : "the worktree folder does not exist; git still has the entry",
                });
                continue;
            }

            if (wt.Branch is not null)
            {
                checkedOut[wt.Branch] = wt;
            }
            else
            {
                items.Add(await EvaluateDetachedAsync(context, wt));
            }
        }

        foreach (var branch in branches)
        {
            checkedOut.TryGetValue(branch.Name, out var wt);
            if (wt is { IsMain: true })
            {
                continue; // The MainCheckout item already describes this branch.
            }

            if (protectedSet.Contains(branch.Name))
            {
                if (wt is not null)
                {
                    items.Add(new SweepItem
                    {
                        Repo = repoPath, Kind = ItemKind.Branch, Branch = branch.Name, WorktreePath = SafeNormalize(wt.Path), Tip = branch.Tip,
                        Verdict = Verdict.Keep, Reason = "protected branch",
                    });
                }

                continue;
            }

            if (foreignBranches.Contains(branch.Name))
            {
                items.Add(new SweepItem
                {
                    Repo = repoPath, Kind = ItemKind.Branch, Branch = branch.Name, Tip = branch.Tip,
                    Verdict = Verdict.Keep, Reason = "the branch is in a worktree of the other system",
                });
                continue;
            }

            items.Add(await EvaluateBranchAsync(context, branch, wt, ct));
        }

        return items;
    }

    private sealed record RepoContext(GitRepository Repo, HashSet<string> Protected, List<string> RemoteProtected, GitHubRepo? GitHub);

    private async Task<SweepItem> EvaluateBranchAsync(RepoContext ctx, BranchEntry branch, WorktreeEntry? wt, CancellationToken ct)
    {
        var item = new SweepItem
        {
            Repo = ctx.Repo.Path, Kind = ItemKind.Branch, Branch = branch.Name,
            WorktreePath = wt is null ? null : SafeNormalize(wt.Path), Tip = branch.Tip,
        };

        if (wt is { Locked: true })
        {
            item.Verdict = Verdict.Keep;
            item.Reason = "locked worktree (git worktree lock)";
            return item;
        }

        var (verdict, reason, pr) = await DecideByHistoryAsync(ctx, branch, ct);
        item.Verdict = verdict;
        item.Reason = reason;
        item.PullRequest = pr;

        if (wt is not null)
        {
            var status = await ctx.Repo.GetStatusAsync(item.WorktreePath!, options.StatusRules);
            item.Changes = status.Blocking;
            item.IgnoredChanges = status.Ignored;
            if (status.Error is not null)
            {
                Downgrade(item, status.Error);
            }
            else if (status.Blocking.Count > 0)
            {
                Downgrade(item, $"local changes: {Summarize(status.Blocking)}");
            }
        }

        return item;
    }

    /// <summary>Decides by the PR on GitHub and by the commits that are not on the protected branches.</summary>
    private async Task<(Verdict, string, PullRequestInfo?)> DecideByHistoryAsync(RepoContext ctx, BranchEntry branch, CancellationToken ct)
    {
        var repo = ctx.Repo;
        PrLookup? lookup = null;
        if (ctx.GitHub is not null)
        {
            lookup = await prs.FindAsync(ctx.GitHub, branch.Name, ct);
        }

        if (lookup is { Ok: true })
        {
            var open = lookup.Items.FirstOrDefault(p => p.State == "OPEN");
            if (open is not null)
            {
                return (Verdict.Keep, $"PR #{open.Number} is open", open);
            }

            var decision = await DecideByPrStateAsync(repo, branch, lookup.Items.Where(p => p.State == "MERGED").ToList(), merged: true)
                ?? await DecideByPrStateAsync(repo, branch, lookup.Items.Where(p => p.State == "CLOSED").ToList(), merged: false);
            if (decision is not null)
            {
                return decision.Value;
            }
        }

        // No PR decides: the branch is safe if all its commits are already on a protected branch of origin.
        if (ctx.RemoteProtected.Count > 0)
        {
            var bases = string.Join(", ", ctx.RemoteProtected.Select(r => r["refs/remotes/".Length..]));
            var own = await repo.CountCommitsNotInAsync(branch.Tip, ctx.RemoteProtected);
            if (own == 0)
            {
                var created = await repo.GetBranchCreatedAsync(branch.Name);
                if (created is null)
                {
                    return (Verdict.Review, $"no commits outside {bases}, but the age of the branch is unknown (no reflog)", null);
                }

                var age = _clock.GetUtcNow() - created.Value;
                if (age < options.MinAge)
                {
                    return (Verdict.Keep, $"branch created {FormatAge(age)} ago; wait for --min-age {FormatAge(options.MinAge)}", null);
                }

                return (Verdict.Remove, $"no commits outside {bases}", null);
            }

            if (lookup is { Ok: true } && own is not null)
            {
                return (Verdict.Review, $"{own} commit(s) without a PR and outside {bases}", null);
            }
        }

        if (ctx.GitHub is null)
        {
            return (Verdict.Review, "origin is not on GitHub; cannot check the PR", null);
        }

        if (lookup is { Ok: false })
        {
            return (Verdict.Review, $"GitHub lookup failed: {lookup.Error}", null);
        }

        return (Verdict.Review, "no PR and no protected branch on origin to compare with", null);
    }

    private static async Task<(Verdict, string, PullRequestInfo?)?> DecideByPrStateAsync(
        GitRepository repo, BranchEntry branch, List<PullRequestInfo> candidates, bool merged)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        var missing = new List<PullRequestInfo>();
        foreach (var pr in candidates)
        {
            var contained = pr.HeadRefOid == branch.Tip;
            if (!contained)
            {
                if (!await repo.CommitExistsAsync(pr.HeadRefOid))
                {
                    missing.Add(pr);
                    continue;
                }

                contained = await repo.IsAncestorAsync(branch.Tip, pr.HeadRefOid);
            }

            if (contained)
            {
                return merged
                    ? (Verdict.Remove, $"PR #{pr.Number} merged into {pr.BaseRefName}", pr)
                    : (Verdict.Remove, $"PR #{pr.Number} closed without merge; the commits stay on GitHub in refs/pull/{pr.Number}/head", pr);
            }
        }

        var first = candidates[0];
        var word = merged ? "merged" : "closed";
        return missing.Count > 0
            ? (Verdict.Review, $"PR #{missing[0].Number} {word}, but the last commit of the PR is not in this clone (run git fetch)", missing[0])
            : (Verdict.Review, $"the branch has commits that are not in PR #{first.Number} ({word})", first);
    }

    private async Task<SweepItem> EvaluateDetachedAsync(RepoContext ctx, WorktreeEntry wt)
    {
        var item = new SweepItem
        {
            Repo = ctx.Repo.Path, Kind = ItemKind.DetachedWorktree, WorktreePath = SafeNormalize(wt.Path), Tip = wt.Head,
        };

        if (wt.Locked)
        {
            item.Verdict = Verdict.Keep;
            item.Reason = "locked worktree (git worktree lock)";
            return item;
        }

        var status = await ctx.Repo.GetStatusAsync(item.WorktreePath, options.StatusRules);
        item.Changes = status.Blocking;
        item.IgnoredChanges = status.Ignored;

        var unpublished = wt.Head is null ? null : await ctx.Repo.CountCommitsNotInAsync(wt.Head, ["--remotes"]);
        if (unpublished == 0)
        {
            item.Verdict = Verdict.Remove;
            item.Reason = "detached HEAD on a commit that is already on a remote";
        }
        else
        {
            item.Verdict = Verdict.Review;
            item.Reason = unpublished is null ? "detached HEAD; cannot read the commits" : $"detached HEAD with {unpublished} commit(s) outside the remotes";
        }

        if (status.Error is not null)
        {
            Downgrade(item, status.Error);
        }
        else if (status.Blocking.Count > 0)
        {
            Downgrade(item, $"local changes: {Summarize(status.Blocking)}");
        }

        return item;
    }

    /// <summary>Changes "remove" to "review". An item already in "review" or "keep" only gets the extra reason.</summary>
    private static void Downgrade(SweepItem item, string reason)
    {
        if (item.Verdict == Verdict.Remove)
        {
            item.Verdict = Verdict.Review;
        }

        item.Reason = $"{item.Reason}; {reason}";
    }

    internal static string Summarize(IReadOnlyList<string> changes) =>
        changes.Count <= 3 ? string.Join(", ", changes) : $"{string.Join(", ", changes.Take(3))} (+{changes.Count - 3})";

    internal static string FormatAge(TimeSpan age) =>
        age.TotalHours >= 48 ? $"{(int)age.TotalDays}d"
        : age.TotalMinutes >= 60 ? $"{(int)age.TotalHours}h"
        : $"{Math.Max(0, (int)age.TotalMinutes).ToString(CultureInfo.InvariantCulture)}min";

    private static string SafeNormalize(string path) => Paths.IsForeign(path) ? path : Paths.Normalize(path);
}
