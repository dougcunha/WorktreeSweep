using Xunit;

namespace WorktreeSweep.Tests;

public sealed class ParsingTests
{
    [Theory]
    [InlineData("https://github.com/Acme/web-app.git", "Acme", "web-app")]
    [InlineData("https://github.com/acme/shared-lib", "acme", "shared-lib")]
    [InlineData("git@github.com:Acme/admin.git", "Acme", "admin")]
    [InlineData("ssh://git@github.com/acme/app.git", "acme", "app")]
    [InlineData("https://user@github.com/acme/app.git/", "acme", "app")]
    public void Parses_github_urls(string url, string owner, string name)
    {
        var repo = GitHubRepo.Parse(url, ["github.com"]);
        Assert.NotNull(repo);
        Assert.Equal(owner, repo.Owner);
        Assert.Equal(name, repo.Name);
        Assert.Equal($"{owner}/{name}", repo.Slug);
    }

    [Theory]
    [InlineData("https://gitlab.com/acme/app.git")]
    [InlineData("D:/Projetos/origin.git")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_non_github_urls(string? url) =>
        Assert.Null(GitHubRepo.Parse(url, ["github.com"]));

    [Theory]
    [InlineData("**/D:/", "Acme.Sales/D:/", true)]
    [InlineData("**/d:/", "Acme.Api/d:/", true)]
    [InlineData("**/D:/**", "Acme.Sales/D:/", true)]
    [InlineData("**/bin --disable-build-servers/", "Acme.Logging/bin --disable-build-servers/", true)]
    [InlineData("**/junk/", "junk/", true)]
    [InlineData("*.log", "a/b.log", false)]
    [InlineData("*.log", "b.log", true)]
    [InlineData("**/D:/", "src/Program.cs", false)]
    public void Glob_matches_paths(string pattern, string path, bool expected) =>
        Assert.Equal(expected, new Glob(pattern).IsMatch(path));

    [Theory]
    [InlineData("0", 0)]
    [InlineData("30m", 30)]
    [InlineData("12h", 720)]
    [InlineData("2d", 2880)]
    public void Parses_durations(string text, double minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), ParsedArgs.ParseDuration(text));

    [Theory]
    [InlineData("abc")]
    [InlineData("10")]
    [InlineData("-1h")]
    public void Rejects_bad_durations(string text) =>
        Assert.Throws<UsageException>(() => ParsedArgs.ParseDuration(text));

    [Fact]
    public void Parses_worktree_porcelain()
    {
        const string input = "worktree /r\0HEAD aaa\0branch refs/heads/master\0\0" +
                             "worktree /w1\0HEAD bbb\0branch refs/heads/feat/x\0locked\0\0" +
                             "worktree /w2\0HEAD ccc\0detached\0prunable gitdir file points to non-existent location\0\0";
        var list = GitRepository.ParseWorktrees(input);

        Assert.Equal(3, list.Count);
        Assert.True(list[0].IsMain);
        Assert.Equal("feat/x", list[1].Branch);
        Assert.True(list[1].Locked);
        Assert.True(list[2].Detached);
        Assert.True(list[2].Prunable);
        Assert.False(list[2].IsMain);
    }

    [Fact]
    public void Parses_gh_json()
    {
        const string json = """[{"number":287,"state":"MERGED","baseRefName":"production","headRefOid":"f1ed","url":"u"}]""";
        var pr = Assert.Single(GhPullRequestProvider.Parse(json));
        Assert.Equal(287, pr.Number);
        Assert.Equal("production", pr.BaseRefName);
    }

    [Fact]
    public void Detects_paths_of_the_other_system()
    {
        Assert.Equal(OperatingSystem.IsWindows(), Paths.IsForeign("/home/user/projects/wt"));
        Assert.Equal(!OperatingSystem.IsWindows(), Paths.IsForeign("D:/Projetos/wt"));
        // How git on Linux shows a gitdir "D:/..."; on Windows, the leading "/" already marks the other system.
        Assert.True(Paths.IsForeign("/tmp/r/.git/worktrees/wt/D:/Projetos/wt"));
    }
}
