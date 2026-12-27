using NextDiffer.Core;

namespace NextDiffer.Core.Tests;

public sealed class BranchComparisonTests : IDisposable
{
    private const string Base = "refs/remotes/origin/master";
    private const string Branch = "refs/heads/feature/x";
    private readonly SampleRepo _sample = new();

    public void Dispose() => _sample.Dispose();

    private async Task<Dictionary<string, FileChange>> ChangesAsync() =>
        (await _sample.Repository.GetChangesAsync(await _sample.Repository.CompareBranchAsync(Base, Branch)))
        .ToDictionary(c => c.Path);

    [Fact]
    public async Task Shows_every_kind_of_change_with_line_counts()
    {
        _sample.Git("switch", "-q", "-c", "feature/x");
        _sample.Git("mv", "src/old name.txt", "src/new näme.txt");
        _sample.Git("rm", "-q", "gone.txt");
        _sample.Write("src/app.cs", string.Concat(Enumerable.Range(1, 30).Select(i => i == 5 ? "changed\n" : $"line {i}\n")));
        _sample.Write("docs/added.md", "a\nb\n");
        _sample.Write("logo.bin", [1, 0, 2, 0]);
        _sample.Commit("Work");

        var changes = await ChangesAsync();

        Assert.Equal(5, changes.Count);
        Assert.Equal((ChangeKind.Modified, 1, 1), Summary(changes["src/app.cs"]));
        Assert.Equal((ChangeKind.Added, 2, 0), Summary(changes["docs/added.md"]));
        Assert.Equal((ChangeKind.Deleted, 0, 1), Summary(changes["gone.txt"]));
        Assert.Equal((ChangeKind.Renamed, 0, 0), Summary(changes["src/new näme.txt"]));
        Assert.Equal("src/old name.txt", changes["src/new näme.txt"].OldPath);
        Assert.True(changes["logo.bin"].IsBinary);

        static (ChangeKind, int, int) Summary(FileChange c) => (c.Kind, c.Added, c.Removed);
    }

    [Fact]
    public async Task Leaves_out_newer_work_on_master()
    {
        _sample.Git("switch", "-q", "-c", "feature/x");
        _sample.Write("mine.txt", "mine\n");
        _sample.Commit("Mine");
        _sample.Git("switch", "-q", "master");
        _sample.Write("theirs.txt", "theirs\n");
        _sample.Commit("Theirs");
        _sample.Git("push", "-q");

        Assert.Equal(["mine.txt"], (await ChangesAsync()).Keys);
    }

    [Fact]
    public async Task Merging_master_into_the_branch_adds_no_foreign_changes()
    {
        _sample.Git("switch", "-q", "-c", "feature/x");
        _sample.Write("mine.txt", "mine\n");
        _sample.Commit("Mine");
        _sample.Git("switch", "-q", "master");
        _sample.Write("theirs.txt", "theirs\n");
        _sample.Commit("Theirs");
        _sample.Git("push", "-q");
        _sample.Git("switch", "-q", "feature/x");
        _sample.Git("merge", "-q", "--no-edit", "master");

        Assert.Equal(["mine.txt"], (await ChangesAsync()).Keys);
        var commits = await _sample.Repository.GetCommitsAsync(Base, Branch);
        Assert.Equal(2, commits.Count);
        var merge = await _sample.Repository.CompareCommitAsync(commits.Single(c => c.Subject.StartsWith("Merge")));
        Assert.Equal(["theirs.txt"], (await _sample.Repository.GetChangesAsync(merge)).Select(c => c.Path));
    }

    [Fact]
    public async Task Unrelated_history_gives_a_clear_error()
    {
        _sample.Git("switch", "-q", "--orphan", "feature/x");
        _sample.Write("root.txt", "root\n");
        _sample.Commit("Root");

        var error = await Assert.ThrowsAsync<GitException>(ChangesAsync);
        Assert.Contains("no common history", error.Message);

        var root = Assert.Single(await _sample.Repository.GetCommitsAsync(Base, Branch));
        Assert.Null(root.ParentSha);
        var changes = await _sample.Repository.GetChangesAsync(await _sample.Repository.CompareCommitAsync(root));
        Assert.Equal(["root.txt"], changes.Select(c => c.Path));
    }
}
