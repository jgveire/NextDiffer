using System.Collections.Concurrent;
using NextDiffer.Core;

namespace NextDiffer.Core.Tests;

public sealed class RepositoryWatcherTests : IDisposable
{
    private readonly SampleRepo _sample = new();
    private readonly ConcurrentQueue<DiskChange> _seen = new();

    public void Dispose() => _sample.Dispose();

    [Theory]
    [InlineData("src/app.cs", DiskChange.Files)]
    [InlineData(@"src\deep\app.cs", DiskChange.Files)]
    [InlineData(".gitignore", DiskChange.Files)]
    [InlineData(@"src\App\bin\Debug\app.dll", null)]
    [InlineData("web/node_modules/a/index.js", null)]
    [InlineData(".git", null)]
    [InlineData(".git/HEAD", DiskChange.Git)]
    [InlineData(".git/refs/heads/feature/x", DiskChange.Git)]
    [InlineData(".git/index", DiskChange.Git)]
    [InlineData(".git/index.lock", null)]
    [InlineData(".git/objects/ab/cdef", null)]
    [InlineData(".git/worktrees/other/HEAD", DiskChange.Git)]
    public void Classifies_paths(string path, DiskChange? expected) =>
        Assert.Equal(expected, RepositoryWatcher.Classify(path));

    [Fact]
    public async Task Reports_edits_and_commits_but_not_reading()
    {
        using var watcher = await StartAsync(_sample.Repository);

        await _sample.Repository.GetChangesAsync(await _sample.Repository.CompareWorkingTreeAsync());
        await Task.Delay(300);
        Assert.Empty(_seen);

        _sample.Write("src/app.cs", "edited\n");
        await WaitForAsync(DiskChange.Files);
        _sample.Commit("Edit");
        await WaitForAsync(DiskChange.Git);
    }

    [Fact]
    public async Task Reports_commits_in_a_linked_worktree()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_sample.Path)!, "linked");
        _sample.Git("worktree", "add", "-q", "-b", "other", folder);
        using var watcher = await StartAsync(new GitRepository(folder));

        SampleRepo.Run(folder, "commit", "-q", "--allow-empty", "-m", "Empty");
        await WaitForAsync(DiskChange.Git);
    }

    private async Task<RepositoryWatcher> StartAsync(GitRepository repository)
    {
        var watcher = new RepositoryWatcher(repository.Path, await repository.GetGitDirectoryAsync());
        watcher.Changed += _seen.Enqueue;
        return watcher;
    }

    private async Task WaitForAsync(DiskChange expected)
    {
        for (var i = 0; i < 100 && !_seen.Contains(expected); i++) await Task.Delay(50);
        Assert.Contains(expected, _seen);
    }
}
