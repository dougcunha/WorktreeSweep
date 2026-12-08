using System.Runtime.CompilerServices;

namespace WorktreeSweep.Tests;

/// <summary>
/// Creates temporary git repositories with a local origin that looks like GitHub
/// (remote.origin.url = https://github.com/acme/app.git, with url.insteadOf pointing to the local folder).
/// </summary>
internal sealed class GitSandbox : IDisposable
{
    public const string GitHubUrl = "https://github.com/acme/app.git";

    public GitSandbox()
    {
        Root = Path.Combine(Path.GetTempPath(), "wtsweep-tests", Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Root);
        Origin = Path.Combine(Root, "origin.git");
        Main = Path.Combine(Root, "app");

        var seed = Path.Combine(Root, "seed");
        Git(Root, "init", "-b", "master", seed);
        File.WriteAllText(Path.Combine(seed, "README.md"), "seed\n");
        Git(seed, "add", ".");
        Git(seed, "commit", "-m", "initial");
        Git(seed, "branch", "production");
        Git(Root, "clone", "--bare", seed, Origin);
        Git(Root, "clone", Origin, Main);
        Git(Main, "config", "remote.origin.url", GitHubUrl);
        Git(Main, "config", $"url.{Origin}.insteadOf", GitHubUrl);
        Git(Main, "fetch", "origin");
    }

    public string Root { get; }

    public string Origin { get; }

    public string Main { get; }

    [ModuleInitializer]
    internal static void IsolateGitConfig()
    {
        // The tests do not use the global configuration of the user (hooks, commit signing, etc.).
        var dir = Path.Combine(Path.GetTempPath(), "wtsweep-tests");
        Directory.CreateDirectory(dir);
        var config = Path.Combine(dir, "gitconfig");
        File.WriteAllText(config, """
            [user]
                name = wtsweep
                email = wtsweep@example.invalid
            [init]
                defaultBranch = master
            [commit]
                gpgsign = false
            [core]
                autocrlf = false
                longpaths = true
            [protocol "file"]
                allow = always
            [advice]
                detachedHead = false
            """);
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
    }

    public static string Git(string dir, params string[] args)
    {
        var result = ProcessRunner.RunAsync("git", ["-C", dir, .. args]).GetAwaiter().GetResult();
        if (!result.Ok)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed in {dir}: {result.StdErr}");
        }

        return result.StdOut.Trim();
    }

    /// <summary>Creates a worktree with a new branch and 1 commit. Returns the worktree path.</summary>
    public string AddWorktree(string branch, bool commit = true, string? from = null)
    {
        var path = Path.Combine(Root, "wt-" + branch.Replace('/', '-'));
        Git(Main, "worktree", "add", "-b", branch, path, from ?? "origin/master");
        if (commit)
        {
            Commit(path, $"{branch.Replace('/', '-')}.txt", branch);
        }

        return path;
    }

    public string Commit(string dir, string file, string content)
    {
        File.WriteAllText(Path.Combine(dir, file), content + "\n");
        Git(dir, "add", file);
        Git(dir, "commit", "-m", $"change {file}");
        return Git(dir, "rev-parse", "HEAD");
    }

    public string Tip(string branch) => Git(Main, "rev-parse", $"refs/heads/{branch}");

    public bool BranchExists(string branch) =>
        ProcessRunner.RunAsync("git", ["-C", Main, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"]).GetAwaiter().GetResult().Ok;

    /// <summary>Creates a junction (Windows) or a symlink (Linux) to a folder.</summary>
    public static void CreateDirectoryLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            var result = ProcessRunner.RunAsync("cmd.exe", ["/c", "mklink", "/J", link, target]).GetAwaiter().GetResult();
            if (!result.Ok)
            {
                throw new InvalidOperationException($"mklink failed:{result.StdErr}{result.StdOut}");
            }
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The temporary folder stays behind; this is not a test failure.
        }
    }
}

internal sealed class FakePrProvider : IPullRequestProvider
{
    private readonly Dictionary<string, PrLookup> _byBranch = new(StringComparer.Ordinal);

    public PrLookup Default { get; set; } = new([], null);

    public List<string> Queries { get; } = [];

    public FakePrProvider Set(string branch, params PullRequestInfo[] prs)
    {
        _byBranch[branch] = new PrLookup(prs, null);
        return this;
    }

    public FakePrProvider Fail(string branch, string error)
    {
        _byBranch[branch] = new PrLookup([], error);
        return this;
    }

    public Task<PrLookup> FindAsync(GitHubRepo repo, string branch, CancellationToken ct = default)
    {
        lock (Queries)
        {
            Queries.Add(branch);
        }

        return Task.FromResult(_byBranch.GetValueOrDefault(branch, Default));
    }

    public static PullRequestInfo Merged(int number, string head, string baseRef = "master") => new(number, "MERGED", baseRef, head, null);

    public static PullRequestInfo Closed(int number, string head) => new(number, "CLOSED", "master", head, null);

    public static PullRequestInfo Open(int number, string head) => new(number, "OPEN", "master", head, null);
}
