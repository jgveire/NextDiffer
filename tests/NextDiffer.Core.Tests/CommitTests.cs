using NextDiffer.Core;

namespace NextDiffer.Core.Tests;

public sealed class CommitTests : IDisposable
{
    private readonly SampleRepo _sample = new();

    public void Dispose() => _sample.Dispose();

    [Fact]
    public async Task Lists_branch_commits_newest_first_and_compares_each_with_its_parent()
    {
        _sample.Git("switch", "-q", "-c", "feature/x");
        _sample.Write("a.txt", "a\n");
        _sample.Commit("First | with \"quotes\"");
        _sample.Write("b.txt", "b\n");
        _sample.Commit("Second");

        var commits = await _sample.Repository.GetCommitsAsync("refs/remotes/origin/master", "refs/heads/feature/x");

        Assert.Equal(["Second", "First | with \"quotes\""], commits.Select(c => c.Subject));
        Assert.All(commits, c => Assert.Equal("Sample Author", c.Author));
        var second = await _sample.Repository.CompareCommitAsync(commits[0]);
        Assert.Equal(["b.txt"], (await _sample.Repository.GetChangesAsync(second)).Select(c => c.Path));
    }

    [Fact]
    public async Task Reads_both_sides_of_a_renamed_file_and_old_encodings()
    {
        _sample.Git("switch", "-q", "-c", "feature/x");
        _sample.Git("mv", "src/old name.txt", "moved.txt");
        _sample.Write("moved.txt", "one\ntwo\nthree\nfour\nFIVE\n");
        _sample.Write("latin.txt", [0x63, 0x61, 0x66, 0xE9]);
        _sample.Write("bom.txt", [0xEF, 0xBB, 0xBF, 0x68, 0x69]);
        _sample.Commit("Rename");

        var repo = _sample.Repository;
        var changes = (await repo.GetChangesAsync(
            await repo.CompareBranchAsync("refs/remotes/origin/master", "refs/heads/feature/x"))).ToDictionary(c => c.Path);

        var moved = await repo.GetContentsAsync(changes["moved.txt"], false);
        Assert.EndsWith("five\n", moved.Old);
        Assert.EndsWith("FIVE\n", moved.New);
        Assert.Equal("café", (await repo.GetContentsAsync(changes["latin.txt"], false)).New);
        Assert.Equal("hi", (await repo.GetContentsAsync(changes["bom.txt"], false)).New);
    }

    [Fact]
    public async Task Large_files_load_only_on_request()
    {
        _sample.Git("switch", "-q", "-c", "feature/x");
        _sample.Write("big.txt", new string('x', GitRepository.LargeFileBytes + 1));
        _sample.Commit("Big");

        var repo = _sample.Repository;
        var change = Assert.Single(await repo.GetChangesAsync(
            await repo.CompareBranchAsync("refs/remotes/origin/master", "refs/heads/feature/x")));

        Assert.True((await repo.GetContentsAsync(change, false)).IsTooLarge);
        Assert.Equal(GitRepository.LargeFileBytes + 1, (await repo.GetContentsAsync(change, true)).New.Length);
    }
}
