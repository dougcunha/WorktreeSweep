using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using WorktreeSweep;

Console.OutputEncoding = Encoding.UTF8;
return await Cli.RunAsync(args, Console.Out, Console.Error);

internal static class Cli
{
    private const string Usage = """
        wtsweep - lists and removes git worktrees and branches that are already merged.

        Usage:
          wtsweep list   [options]            Shows all worktrees and branches with the proposed action.
          wtsweep clean  [options]            Shows only the items that can be removed. Removes nothing.
          wtsweep clean  [options] --apply    Removes the items with the action REMOVE.
          wtsweep config [init]               Shows the configuration, or creates the initial file.

        Options:
          --root <dir>           Looks for repositories in this folder (repeatable). Replaces "roots" of the configuration.
          --repo <dir>           Analyzes only this repository (repeatable). Accepts a worktree or a submodule.
          --worktree-dir <dir>   Looks for leftover folders in this folder (repeatable).
          --include-untracked    Untracked files do not block a removal.
          --min-age <time>       Minimum age of a branch without a PR and without commits of its own (e.g. 12h, 2d). Default: 24h.
          --no-github            Does not look up PRs. The decision uses only local git.
          --json                 JSON output.
          -v, --verbose          Shows the accepted changes and the changes that block.
          --config <file>        Uses another configuration file.
          -h, --help             Shows this help.
          --version              Shows the version.

        Actions:
          REMOVE   Merged or closed PR that contains the branch commit, or a branch without commits of its own.
          REVIEW   Local changes, commits without a PR, GitHub failure or an unclear case. Never removed.
          KEEP     Open PR, protected branch, locked worktree or worktree of the other system.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, IPullRequestProvider? prProvider = null)
    {
        ParsedArgs parsed;
        try
        {
            parsed = ParsedArgs.Parse(args);
        }
        catch (UsageException ex)
        {
            await error.WriteLineAsync($"Error: {ex.Message}");
            await error.WriteLineAsync("Run \"wtsweep --help\" to see the options.");
            return 2;
        }

        if (parsed.Help || parsed.Command is null)
        {
            await output.WriteLineAsync(Usage);
            return parsed.Help ? 0 : 2;
        }

        if (parsed.Version)
        {
            await output.WriteLineAsync(typeof(Cli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?");
            return 0;
        }

        var configPath = parsed.ConfigPath ?? SweepConfig.DefaultPath;
        SweepConfig config;
        try
        {
            config = SweepConfig.Load(configPath);
        }
        catch (JsonException ex)
        {
            await error.WriteLineAsync($"Error: the configuration in {configPath} is not valid: {ex.Message}");
            return 2;
        }

        return parsed.Command switch
        {
            "config" => await ConfigAsync(parsed, configPath, config, output, error),
            "list" or "clean" => await SweepAsync(parsed, config, configPath, output, error, prProvider),
            _ => await UnknownAsync(parsed.Command, error),
        };
    }

    private static async Task<int> UnknownAsync(string command, TextWriter error)
    {
        await error.WriteLineAsync($"Error: unknown command \"{command}\". Use list, clean or config.");
        return 2;
    }

    private static async Task<int> ConfigAsync(ParsedArgs parsed, string configPath, SweepConfig config, TextWriter output, TextWriter error)
    {
        if (parsed.Positionals.FirstOrDefault() == "init")
        {
            if (File.Exists(configPath))
            {
                await error.WriteLineAsync($"Error: the file already exists: {configPath}");
                return 1;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
            await File.WriteAllTextAsync(configPath, SweepConfig.CreateTemplate().ToJson());
            await output.WriteLineAsync($"Configuration created: {configPath}");
            await output.WriteLineAsync("Edit \"roots\" and \"worktreeDirs\" with your folders.");
            return 0;
        }

        await output.WriteLineAsync($"File: {configPath}{(File.Exists(configPath) ? "" : " (does not exist; default values)")}");
        await output.WriteLineAsync(config.ToJson());
        return 0;
    }

    private static async Task<int> SweepAsync(ParsedArgs parsed, SweepConfig config, string configPath, TextWriter output, TextWriter error, IPullRequestProvider? prProvider)
    {
        var clean = parsed.Command == "clean";
        if (parsed.Apply && !clean)
        {
            await error.WriteLineAsync("Error: --apply works only with \"wtsweep clean\".");
            return 2;
        }

        var options = new SweepOptions(
            config.GitPath,
            config.ProtectedBranches,
            config.UntrackedIgnore.Select(p => new Glob(p)).ToList(),
            parsed.IncludeUntracked,
            parsed.MinAge ?? TimeSpan.FromHours(config.MinAgeHours),
            config.GitHubHosts);

        List<string> repos;
        if (parsed.Repos.Count > 0)
        {
            repos = [];
            foreach (var path in parsed.Repos)
            {
                var resolved = await RepoDiscovery.ResolveRepositoryAsync(SweepConfig.ExpandPath(path), config.GitPath);
                if (resolved is null)
                {
                    await error.WriteLineAsync($"Error: not a git repository: {path}");
                    return 2;
                }

                repos.Add(resolved);
            }
        }
        else
        {
            var roots = (parsed.Roots.Count > 0 ? parsed.Roots : config.Roots).Select(SweepConfig.ExpandPath).ToList();
            if (roots.Count == 0)
            {
                await error.WriteLineAsync($"Error: no folder to analyze. Use --root or --repo, or create the configuration with \"wtsweep config init\" ({configPath}).");
                return 2;
            }

            repos = RepoDiscovery.FindRepositories(roots, config.ScanDepth);
        }

        // With --repo, the worktree folders of the configuration are used only if the user gives --worktree-dir.
        var worktreeDirs = (parsed.WorktreeDirs.Count > 0 ? parsed.WorktreeDirs : parsed.Repos.Count > 0 ? [] : config.WorktreeDirs)
            .Select(SweepConfig.ExpandPath)
            .ToList();

        IPullRequestProvider prs = prProvider ?? (parsed.NoGitHub ? new DisabledPullRequestProvider() : new GhPullRequestProvider(config.GhPath));
        var report = await new Analyzer(options, prs).AnalyzeAsync(repos, worktreeDirs);

        if (parsed.Apply)
        {
            await new Cleaner(options).ApplyAsync(report);
        }

        var shown = clean ? report.Items.Where(i => i.Verdict == Verdict.Remove).ToList() : report.Items;
        if (parsed.Json)
        {
            ReportWriter.WriteJson(output, report, parsed.Apply);
        }
        else
        {
            ReportWriter.WriteTable(output, shown, parsed.Verbose);
            ReportWriter.WriteSummary(output, report, clean, parsed.Apply);
        }

        var failed = report.Items.Any(i => i.Applied == false);
        return failed || report.Errors.Count > 0 ? 1 : 0;
    }
}

internal sealed class UsageException(string message) : Exception(message);

internal sealed class ParsedArgs
{
    public string? Command { get; private set; }

    public List<string> Positionals { get; } = [];

    public List<string> Roots { get; } = [];

    public List<string> Repos { get; } = [];

    public List<string> WorktreeDirs { get; } = [];

    public bool Apply { get; private set; }

    public bool Json { get; private set; }

    public bool Verbose { get; private set; }

    public bool IncludeUntracked { get; private set; }

    public bool NoGitHub { get; private set; }

    public bool Help { get; private set; }

    public bool Version { get; private set; }

    public TimeSpan? MinAge { get; private set; }

    public string? ConfigPath { get; private set; }

    public static ParsedArgs Parse(IReadOnlyList<string> args)
    {
        var parsed = new ParsedArgs();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string Next() => i + 1 < args.Count ? args[++i] : throw new UsageException($"the option {arg} needs a value");

            switch (arg)
            {
                case "-h" or "--help": parsed.Help = true; break;
                case "--version": parsed.Version = true; parsed.Command ??= "version"; break;
                case "--apply": parsed.Apply = true; break;
                case "--json": parsed.Json = true; break;
                case "-v" or "--verbose": parsed.Verbose = true; break;
                case "--include-untracked": parsed.IncludeUntracked = true; break;
                case "--no-github": parsed.NoGitHub = true; break;
                case "--root": parsed.Roots.Add(Next()); break;
                case "--repo": parsed.Repos.Add(Next()); break;
                case "--worktree-dir": parsed.WorktreeDirs.Add(Next()); break;
                case "--config": parsed.ConfigPath = Next(); break;
                case "--min-age": parsed.MinAge = ParseDuration(Next()); break;
                default:
                    if (arg.StartsWith('-'))
                    {
                        throw new UsageException($"unknown option: {arg}");
                    }

                    if (parsed.Command is null)
                    {
                        parsed.Command = arg;
                    }
                    else
                    {
                        parsed.Positionals.Add(arg);
                    }

                    break;
            }
        }

        return parsed;
    }

    /// <summary>Accepts "0", "30m", "12h" and "2d".</summary>
    internal static TimeSpan ParseDuration(string text)
    {
        if (text == "0")
        {
            return TimeSpan.Zero;
        }

        if (text.Length >= 2 && double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0)
        {
            switch (char.ToLowerInvariant(text[^1]))
            {
                case 'm': return TimeSpan.FromMinutes(value);
                case 'h': return TimeSpan.FromHours(value);
                case 'd': return TimeSpan.FromDays(value);
            }
        }

        throw new UsageException($"invalid time: {text} (use 0, 30m, 12h or 2d)");
    }
}
