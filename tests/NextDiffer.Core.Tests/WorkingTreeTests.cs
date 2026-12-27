using NextDiffer.Core;

namespace NextDiffer.Core.Tests;

public sealed class WorkingTreeTests : IDisposable
{
    private readonly SampleRepo _sample = new();

    public void Dispose() => _sample.Dispose();

    private async Task<Dictionary<string, FileChange>> ChangesAsync() =>
        (await _sample.Repository.GetChangesAsync(await _sample.Repository.CompareWorkingTreeAsync()))
        .ToDictionary(c => c.Path);

    [Fact]
    public async Task Shows_staged_unstaged_deleted_and_untracked_files_but_not_ignored_ones()
    {
        _sample.Write(".gitignore", "*.log\n");
        _sample.Write("staged.txt", "s\n");
        _sample.Git("add", "staged.txt");
        _sample.Write("src/app.cs", "short\n");
        _sample.Write("noise.log", "x");
        File.Delete(System.IO.Path.Combine(_sample.Path, "gone.txt"));

        var changes = await ChangesAsync();

        Assert.Equal([".gitignore", "gone.txt", "src/app.cs", "staged.txt"], changes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(ChangeKind.Deleted, changes["gone.txt"].Kind);
        Assert.Equal(1, changes[".gitignore"].Added);
        Assert.Equal("short\n", (await _sample.Repository.GetContentsAsync(changes["src/app.cs"], false)).New);
    }

    [Fact]
    public async Task Fingerprint_changes_when_the_file_is_edited_again()
    {
        _sample.Write("src/app.cs", "first edit\n");
        var before = (await ChangesAsync())["src/app.cs"].Fingerprint;
        Assert.Equal(before, (await ChangesAsync())["src/app.cs"].Fingerprint);

        _sample.Write("src/app.cs", "second edit\n");
        Assert.NotEqual(before, (await ChangesAsync())["src/app.cs"].Fingerprint);
    }

    [Fact]
    public async Task Reading_changes_leaves_the_repository_untouched()
    {
        _sample.Write("src/app.cs", "edit\n");
        var index = System.IO.Path.Combine(_sample.Path, ".git", "index");
        var before = File.ReadAllBytes(index);

        await ChangesAsync();

        Assert.Equal(before, File.ReadAllBytes(index));
        Assert.False(File.Exists(index + ".lock"));
    }
}
