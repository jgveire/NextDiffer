using NextDiffer.Core;

namespace NextDiffer.Core.Tests;

public sealed class BranchAndFetchTests : IDisposable
{
    private readonly SampleRepo _sample = new("develop");

    public void Dispose() => _sample.Dispose();

    [Fact]
    public async Task Base_follows_origin_head_and_honours_an_override()
    {
        var repo = _sample.Repository;
        Assert.Equal("origin/develop", (await repo.GetBaseAsync(null))!.Name);
        _sample.Git("push", "-q", "origin", "develop:release/1.0");
        Assert.Equal("origin/release/1.0", (await repo.GetBaseAsync("refs/remotes/origin/release/1.0"))!.Name);
        Assert.Equal("origin/develop", (await repo.GetBaseAsync("refs/remotes/origin/missing"))!.Name);
    }

    [Fact]
    public async Task Lists_local_branches_before_remote_ones_without_origin_head()
    {
        _sample.Git("switch", "-q", "-c", "feature/#1-x");
        var branches = await _sample.Repository.GetBranchesAsync();

        Assert.Equal(["origin/develop"], branches.Where(b => b.IsRemote).Select(b => b.Name));
        Assert.Equal("feature/#1-x", Assert.Single(branches, b => b.IsCheckedOut).Name);
        Assert.True(branches[^1].IsRemote);
    }

    [Fact]
    public async Task Fetch_updates_origin_but_not_local_branches_or_removed_remote_branches()
    {
        _sample.Git("push", "-q", "origin", "develop:old");
        var local = _sample.Git("rev-parse", "refs/heads/develop");
        var other = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_sample.Path)!, "other");
        SampleRepo.Run(System.IO.Path.GetDirectoryName(_sample.Path)!, "clone", "-q", _sample.Origin, other);
        File.WriteAllText(System.IO.Path.Combine(other, "new.txt"), "new");
        SampleRepo.Run(other, "add", "-A");
        SampleRepo.Run(other, "commit", "-q", "-m", "Remote work");
        SampleRepo.Run(other, "push", "-q");
        SampleRepo.Run(other, "push", "-q", "origin", "--delete", "old");

        await _sample.Repository.FetchAsync(allowPrompt: false);

        Assert.Equal(local, _sample.Git("rev-parse", "refs/heads/develop"));
        Assert.Equal(SampleRepo.Run(other, "rev-parse", "HEAD"), _sample.Git("rev-parse", "refs/remotes/origin/develop"));
        Assert.NotNull(await _sample.Repository.ResolveAsync("refs/remotes/origin/old"));
    }

    [Fact]
    public async Task Failed_fetch_reports_the_reason()
    {
        _sample.Git("remote", "set-url", "origin", _sample.Origin + "-missing");
        var error = await Assert.ThrowsAsync<GitException>(() => _sample.Repository.FetchAsync(false));
        Assert.Contains("missing", error.Message);
    }

    [Fact]
    public void Scan_finds_the_clone_without_looking_inside_it()
    {
        Directory.CreateDirectory(System.IO.Path.Combine(_sample.Path, "nested", ".git"));
        var found = RepositoryScanner.Scan(System.IO.Path.GetDirectoryName(_sample.Path)!);
        Assert.Equal(["work"], found.Select(r => r.Name));
    }
}
