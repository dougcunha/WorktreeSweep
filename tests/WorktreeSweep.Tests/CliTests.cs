using System.Text.Json;
using Xunit;
using static WorktreeSweep.Tests.FakePrProvider;

namespace WorktreeSweep.Tests;

/// <summary>Tests of the full CLI: --repo, --json and configuration.</summary>
public sealed class CliTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    /// <summary>Runs the CLI with a configuration file that does not exist, so that the configuration of the user is not used.</summary>
    private async Task<(int Exit, string Out, string Err)> RunAsync(FakePrProvider prs, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var config = Path.Combine(_sandbox.Root, "nao-existe.json");
        var exit = await Cli.RunAsync([.. args, "--config", config], output, error, prs);
        return (exit, output.ToString(), error.ToString());
    }

    private static List<JsonElement> Items(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    [Fact]
    public async Task Json_output_is_valid_and_keeps_portuguese_text()
    {
        _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider().Set("feat", Merged(40, _sandbox.Tip("feat")));

        var (exit, output, _) = await RunAsync(prs, "list", "--repo", _sandbox.Main, "--json");

        Assert.Equal(0, exit);
        Assert.DoesNotContain("\\u00", output);
        var item = Assert.Single(Items(output), i => i.GetProperty("branch").GetString() == "feat");
        Assert.Equal("Remove", item.GetProperty("verdict").GetString());
        Assert.Contains("merged", item.GetProperty("reason").GetString());
        Assert.Equal(40, item.GetProperty("pullRequest").GetProperty("number").GetInt32());
    }

    [Fact]
    public async Task Repo_option_accepts_a_linked_worktree_path()
    {
        var wt = _sandbox.AddWorktree("feat");

        var (exit, output, _) = await RunAsync(new FakePrProvider(), "list", "--repo", wt, "--json");

        Assert.Equal(0, exit);
        var item = Assert.Single(Items(output), i => i.GetProperty("branch").GetString() == "feat");
        Assert.Equal(Paths.Normalize(_sandbox.Main), item.GetProperty("repo").GetString());
    }

    [Fact]
    public async Task Repo_option_accepts_a_submodule_path()
    {
        var libSeed = Path.Combine(_sandbox.Root, "lib-seed");
        GitSandbox.Git(_sandbox.Root, "init", "-b", "master", libSeed);
        _sandbox.Commit(libSeed, "lib.txt", "v1");
        var libOrigin = Path.Combine(_sandbox.Root, "lib.git");
        GitSandbox.Git(_sandbox.Root, "clone", "--bare", libSeed, libOrigin);
        GitSandbox.Git(_sandbox.Main, "submodule", "add", libOrigin, "_lib");
        var lib = Path.Combine(_sandbox.Main, "_lib");
        GitSandbox.Git(lib, "worktree", "add", "-b", "hotfix/lib", Path.Combine(_sandbox.Root, "wt-lib"));

        var (exit, output, _) = await RunAsync(new FakePrProvider(), "list", "--repo", lib, "--json");

        Assert.Equal(0, exit);
        var item = Assert.Single(Items(output), i => i.GetProperty("branch").GetString() == "hotfix/lib");
        Assert.Equal(Paths.Normalize(lib), item.GetProperty("repo").GetString());
    }

    [Fact]
    public async Task Clean_without_apply_removes_nothing()
    {
        var wt = _sandbox.AddWorktree("feat");
        var prs = new FakePrProvider().Set("feat", Merged(41, _sandbox.Tip("feat")));

        var (exit, output, _) = await RunAsync(prs, "clean", "--repo", _sandbox.Main);

        Assert.Equal(0, exit);
        Assert.Contains("Nothing was removed", output);
        Assert.True(Directory.Exists(wt));
        Assert.True(_sandbox.BranchExists("feat"));
    }

    [Fact]
    public async Task Apply_only_works_with_clean()
    {
        var (exit, _, error) = await RunAsync(new FakePrProvider(), "list", "--apply", "--repo", _sandbox.Main);

        Assert.Equal(2, exit);
        Assert.Contains("--apply", error);
    }

    [Fact]
    public void Config_round_trips_with_comments_and_trailing_commas()
    {
        var path = Path.Combine(_sandbox.Root, "config.json");
        File.WriteAllText(path, """
            {
              // comment
              "roots": ["~/projetos"],
              "untrackedIgnore": ["**/D:/"],
              "minAgeHours": 12,
            }
            """);

        var config = SweepConfig.Load(path);

        Assert.Equal(["~/projetos"], config.Roots);
        Assert.Equal(["**/D:/"], config.UntrackedIgnore);
        Assert.Equal(12, config.MinAgeHours);
        Assert.Contains("\"untrackedIgnore\"", config.ToJson());
    }
}
