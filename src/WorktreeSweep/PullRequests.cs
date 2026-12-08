using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WorktreeSweep;

internal sealed partial record GitHubRepo(string Host, string Owner, string Name)
{
    public string Slug => Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        ? $"{Owner}/{Name}"
        : $"{Host}/{Owner}/{Name}";

    /// <summary>Reads https, ssh and scp-like ("git@host:owner/repo.git") URLs. Null when the host is not GitHub.</summary>
    public static GitHubRepo? Parse(string? url, IReadOnlyCollection<string> hosts)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var match = RemoteUrl().Match(url.Trim());
        if (!match.Success)
        {
            return null;
        }

        var host = match.Groups["host"].Value;
        if (!hosts.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        return new GitHubRepo(host, match.Groups["owner"].Value, match.Groups["name"].Value);
    }

    [GeneratedRegex(@"^(?:(?:https?|ssh|git)://(?:[^@/]+@)?(?<host>[^/:]+)(?::\d+)?/|[^@/]+@(?<host>[^:/]+):)(?<owner>[^/]+)/(?<name>[^/]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex RemoteUrl();
}

internal sealed record PrLookup(IReadOnlyList<PullRequestInfo> Items, string? Error)
{
    public bool Ok => Error is null;
}

internal interface IPullRequestProvider
{
    Task<PrLookup> FindAsync(GitHubRepo repo, string branch, CancellationToken ct = default);
}

/// <summary>Finds the PRs of a branch with the GitHub CLI ("gh pr list --head").</summary>
internal sealed class GhPullRequestProvider(string ghPath) : IPullRequestProvider
{
    private readonly SemaphoreSlim _gate = new(4);
    private readonly ConcurrentDictionary<string, Task<PrLookup>> _cache = new(StringComparer.Ordinal);

    public Task<PrLookup> FindAsync(GitHubRepo repo, string branch, CancellationToken ct = default) =>
        _cache.GetOrAdd($"{repo.Slug.ToLowerInvariant()}\n{branch}", _ => QueryAsync(repo, branch, ct));

    private async Task<PrLookup> QueryAsync(GitHubRepo repo, string branch, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var result = await ProcessRunner.RunAsync(
                ghPath,
                ["pr", "list", "-R", repo.Slug, "--head", branch, "--state", "all", "--limit", "100",
                 "--json", "number,state,baseRefName,headRefOid,url"],
                timeout: TimeSpan.FromSeconds(60),
                ct: ct);
            if (!result.Ok)
            {
                return new PrLookup([], result.ErrorLine);
            }

            return new PrLookup(Parse(result.StdOut), null);
        }
        catch (JsonException ex)
        {
            return new PrLookup([], $"invalid response from gh: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static List<PullRequestInfo> Parse(string json)
    {
        var list = new List<PullRequestInfo>();
        using var doc = JsonDocument.Parse(json);
        foreach (var pr in doc.RootElement.EnumerateArray())
        {
            list.Add(new PullRequestInfo(
                pr.GetProperty("number").GetInt32(),
                pr.GetProperty("state").GetString() ?? "",
                pr.GetProperty("baseRefName").GetString() ?? "",
                pr.GetProperty("headRefOid").GetString() ?? "",
                pr.TryGetProperty("url", out var url) ? url.GetString() : null));
        }

        return list;
    }
}

/// <summary>Used with --no-github: every lookup fails, and the result depends only on local git.</summary>
internal sealed class DisabledPullRequestProvider : IPullRequestProvider
{
    public Task<PrLookup> FindAsync(GitHubRepo repo, string branch, CancellationToken ct = default) =>
        Task.FromResult(new PrLookup([], "GitHub lookup is off (--no-github)"));
}
