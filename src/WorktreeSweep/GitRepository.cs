using System.Globalization;

namespace WorktreeSweep;

internal sealed record WorktreeEntry(
    string Path,
    string? Head,
    string? Branch,
    bool Detached,
    bool Bare,
    bool Locked,
    bool Prunable,
    bool IsMain);

internal sealed record BranchEntry(string Name, string Tip, string? Upstream, bool UpstreamGone);

/// <summary>Result of "git status" for a worktree, already split by the safety rules.</summary>
internal sealed record WorktreeStatus(string? Error, List<string> Blocking, List<string> Ignored)
{
    public bool Clean => Error is null && Blocking.Count == 0;
}

/// <summary>Rules that decide if a change blocks the removal of a worktree.</summary>
internal sealed record StatusRules(IReadOnlyList<Glob> UntrackedIgnore, bool IncludeUntracked);

/// <summary>Read and remove git commands for 1 repository.</summary>
internal sealed class GitRepository(string path, string git)
{
    public string Path { get; } = path;

    public string GitExe { get; } = git;

    public Task<ProcessResult> RunAsync(params string[] args) =>
        RunInAsync(Path, args);

    public Task<ProcessResult> RunInAsync(string directory, params string[] args) =>
        ProcessRunner.RunAsync(GitExe, ["-C", directory, .. args]);

    public async Task<List<WorktreeEntry>> GetWorktreesAsync()
    {
        var result = await RunAsync("worktree", "list", "--porcelain", "-z");
        if (!result.Ok)
        {
            throw new GitException($"git worktree list failed: {result.ErrorLine}");
        }

        return ParseWorktrees(result.StdOut);
    }

    internal static List<WorktreeEntry> ParseWorktrees(string porcelainZ)
    {
        var entries = new List<WorktreeEntry>();
        string? path = null, head = null, branch = null;
        bool detached = false, bare = false, locked = false, prunable = false;

        void Flush()
        {
            if (path is not null)
            {
                entries.Add(new WorktreeEntry(path, head, branch, detached, bare, locked, prunable, IsMain: entries.Count == 0));
            }

            path = head = branch = null;
            detached = bare = locked = prunable = false;
        }

        foreach (var field in porcelainZ.Split('\0'))
        {
            if (field.Length == 0)
            {
                Flush();
                continue;
            }

            if (field.StartsWith("worktree ", StringComparison.Ordinal))
            {
                Flush();
                path = field["worktree ".Length..];
            }
            else if (field.StartsWith("HEAD ", StringComparison.Ordinal))
            {
                head = field["HEAD ".Length..];
            }
            else if (field.StartsWith("branch ", StringComparison.Ordinal))
            {
                branch = StripPrefix(field["branch ".Length..], "refs/heads/");
            }
            else if (field == "detached")
            {
                detached = true;
            }
            else if (field == "bare")
            {
                bare = true;
            }
            else if (field == "locked" || field.StartsWith("locked ", StringComparison.Ordinal))
            {
                locked = true;
            }
            else if (field == "prunable" || field.StartsWith("prunable ", StringComparison.Ordinal))
            {
                prunable = true;
            }
        }

        Flush();
        return entries;
    }

    public async Task<List<BranchEntry>> GetBranchesAsync()
    {
        var result = await RunAsync("for-each-ref", "--format=%(refname:short)%09%(objectname)%09%(upstream:short)%09%(upstream:track)", "refs/heads");
        if (!result.Ok)
        {
            throw new GitException($"git for-each-ref failed: {result.ErrorLine}");
        }

        var branches = new List<BranchEntry>();
        foreach (var line in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length < 2)
            {
                continue;
            }

            var upstream = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null;
            var gone = parts.Length > 3 && parts[3].Contains("gone", StringComparison.Ordinal);
            branches.Add(new BranchEntry(parts[0], parts[1], upstream, gone));
        }

        return branches;
    }

    public async Task<string?> GetOriginUrlAsync()
    {
        // Reads the configured value, without the url.*.insteadOf rewrite.
        var result = await RunAsync("config", "--get", "remote.origin.url");
        return result.Ok ? result.StdOut.Trim() : null;
    }

    /// <summary>Name of the default branch of origin, or "master"/"main" when origin/HEAD does not exist.</summary>
    public async Task<string?> GetDefaultBranchAsync()
    {
        var result = await RunAsync("symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD");
        if (result.Ok)
        {
            return StripPrefix(result.StdOut.Trim(), "origin/");
        }

        foreach (var candidate in new[] { "master", "main" })
        {
            if (await RefExistsAsync($"refs/remotes/origin/{candidate}") || await RefExistsAsync($"refs/heads/{candidate}"))
            {
                return candidate;
            }
        }

        return null;
    }

    public async Task<bool> RefExistsAsync(string fullRef) =>
        (await RunAsync("rev-parse", "--verify", "--quiet", fullRef)).Ok;

    public async Task<string?> ResolveAsync(string rev)
    {
        var result = await RunAsync("rev-parse", "--verify", "--quiet", rev + "^{commit}");
        return result.Ok ? result.StdOut.Trim() : null;
    }

    public async Task<bool> CommitExistsAsync(string oid) =>
        (await RunAsync("cat-file", "-e", oid + "^{commit}")).Ok;

    public async Task<bool> IsAncestorAsync(string ancestor, string descendant) =>
        (await RunAsync("merge-base", "--is-ancestor", ancestor, descendant)).ExitCode == 0;

    /// <summary>Number of commits in "tip" that are not in any of the refs. Null when git fails.</summary>
    public async Task<int?> CountCommitsNotInAsync(string tip, IReadOnlyList<string> refs, string? directory = null)
    {
        string[] args = ["rev-list", "--count", tip, "--not", .. refs];
        var result = await RunInAsync(directory ?? Path, args);
        return result.Ok && int.TryParse(result.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    /// <summary>Date of the first reflog entry of the branch, which is its creation date.</summary>
    public async Task<DateTimeOffset?> GetBranchCreatedAsync(string branch)
    {
        var result = await RunAsync("log", "-g", "--format=%ct", $"refs/heads/{branch}");
        if (!result.Ok)
        {
            return null;
        }

        var last = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return long.TryParse(last, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
    }

    public async Task<string> GetCommonDirAsync()
    {
        var result = await RunAsync("rev-parse", "--path-format=absolute", "--git-common-dir");
        if (!result.Ok)
        {
            throw new GitException($"git rev-parse --git-common-dir failed: {result.ErrorLine}");
        }

        return Paths.Normalize(result.StdOut.Trim());
    }

    /// <summary>
    /// Full paths of the initialized submodules, nested ones included. Reads .gitmodules directly,
    /// because "git submodule status" is slow on Windows.
    /// </summary>
    public List<string> GetSubmodulePaths()
    {
        var paths = new List<string>();
        CollectSubmodules(Path, paths, depth: 0);
        return paths;
    }

    private static void CollectSubmodules(string repoPath, List<string> paths, int depth)
    {
        var gitmodules = System.IO.Path.Combine(repoPath, ".gitmodules");
        if (depth > 5 || !File.Exists(gitmodules))
        {
            return;
        }

        foreach (var line in File.ReadLines(gitmodules))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("path", StringComparison.Ordinal))
            {
                continue;
            }

            var eq = trimmed.IndexOf('=');
            if (eq < 0 || trimmed[..eq].Trim() != "path")
            {
                continue;
            }

            var relative = trimmed[(eq + 1)..].Trim().Trim('"');
            var full = Paths.Normalize(System.IO.Path.Combine(repoPath, relative));
            var dotGit = System.IO.Path.Combine(full, ".git");

            // An initialized submodule has .git (a file or a folder).
            if (File.Exists(dotGit) || Directory.Exists(dotGit))
            {
                paths.Add(full);
                CollectSubmodules(full, paths, depth + 1);
            }
        }
    }

    /// <summary>
    /// Reads "git status" of the worktree and sorts the changes. A change to a tracked file always blocks.
    /// A submodule pointer blocks only if the submodule commit is not on any remote.
    /// An untracked file blocks, unless a rule ignores it.
    /// </summary>
    public async Task<WorktreeStatus> GetStatusAsync(string worktreePath, StatusRules rules)
    {
        var result = await RunInAsync(worktreePath, "status", "--porcelain=v2", "-z", "--untracked-files=normal");
        if (!result.Ok)
        {
            return new WorktreeStatus($"git status failed: {result.ErrorLine}", [], []);
        }

        var blocking = new List<string>();
        var ignored = new List<string>();
        var fields = result.StdOut.Split('\0');
        for (var i = 0; i < fields.Length; i++)
        {
            var entry = fields[i];
            if (entry.Length < 2)
            {
                continue;
            }

            switch (entry[0])
            {
                case '1':
                case '2':
                {
                    // "1 XY sub mH mI mW hH hI path" or "2 XY sub mH mI mW hH hI Xscore path" + original path.
                    var parts = entry.Split(' ', entry[0] == '1' ? 9 : 10);
                    var file = parts[^1];
                    var sub = parts[2];
                    if (entry[0] == '2')
                    {
                        i++; // The original path is in the next field.
                    }

                    if (sub[0] == 'S')
                    {
                        var reason = await ClassifySubmoduleChangeAsync(worktreePath, file, sub);
                        if (reason is null)
                        {
                            ignored.Add($"{file} (submodule: published commit)");
                        }
                        else
                        {
                            blocking.Add($"{file} ({reason})");
                        }
                    }
                    else
                    {
                        blocking.Add(file);
                    }

                    break;
                }

                case 'u':
                {
                    var parts = entry.Split(' ', 11);
                    blocking.Add($"{parts[^1]} (conflict)");
                    break;
                }

                case '?':
                {
                    var file = entry[2..];
                    if (rules.UntrackedIgnore.Any(g => g.IsMatch(file)))
                    {
                        ignored.Add($"{file} (ignored by configuration)");
                    }
                    else if (rules.IncludeUntracked)
                    {
                        ignored.Add($"{file} (untracked, --include-untracked)");
                    }
                    else
                    {
                        blocking.Add($"{file} (untracked)");
                    }

                    break;
                }
            }
        }

        return new WorktreeStatus(null, blocking, ignored);
    }

    /// <summary>Null when the submodule change is only a pointer to a commit that is already on a remote.</summary>
    private async Task<string?> ClassifySubmoduleChangeAsync(string worktreePath, string file, string sub)
    {
        // sub = "S<c><m><u>": c = commit changed, m = modified files, u = untracked files.
        if (sub.Length >= 4 && sub[2] == 'M')
        {
            return "submodule with modified files";
        }

        if (sub.Length >= 4 && sub[3] == 'U')
        {
            return "submodule with untracked files";
        }

        var subPath = System.IO.Path.Combine(worktreePath, file);
        var head = await RunInAsync(subPath, "rev-parse", "HEAD");
        if (!head.Ok)
        {
            return "cannot read the submodule";
        }

        var notPublished = await RunInAsync(subPath, "rev-list", "--count", head.StdOut.Trim(), "--not", "--remotes");
        return notPublished.Ok && notPublished.StdOut.Trim() == "0" ? null : "submodule with commits that are not on any remote";
    }

    private static string StripPrefix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;
}

internal sealed class GitException(string message) : Exception(message);
