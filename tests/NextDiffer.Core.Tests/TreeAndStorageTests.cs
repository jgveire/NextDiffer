using NextDiffer.Core;

namespace NextDiffer.Core.Tests;

public sealed class TreeAndStorageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("nextdiffer-store-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static FileChange Change(string path, ChangeKind kind = ChangeKind.Modified, string id = "1") =>
        new(kind, path, null, new GitObject("0", "100644"), new GitObject(id, "100644"), 1, 1, false);

    [Fact]
    public void Tree_puts_folders_first_and_joins_single_folders()
    {
        var tree = FileTree.Build([Change("z.txt"), Change("src/a/b/two.cs"), Change("src/a/b/One.cs"), Change("a.txt")]);

        Assert.Equal(["src/a/b", "a.txt", "z.txt"], tree.Select(n => n.Name));
        Assert.Equal("src/a/b", tree[0].Path);
        Assert.Equal(["One.cs", "two.cs"], tree[0].Children.Select(n => n.Name));
        Assert.Equal(["src/a/b/One.cs", "src/a/b/two.cs", "a.txt", "z.txt"], FileTree.Flatten(tree).Select(c => c.Path));
    }

    [Fact]
    public void Filter_combines_text_and_kind()
    {
        FileChange[] all = [Change("src/App.cs"), Change("src/New.cs", ChangeKind.Added), Change("readme.md")];
        Assert.Equal(["src/App.cs"],
            FileTree.Filter(all, @"SRC\", new HashSet<ChangeKind> { ChangeKind.Modified }).Select(c => c.Path));
    }

    [Fact]
    public void Viewed_marks_survive_a_restart_and_reset_when_the_file_changes()
    {
        new LocalStore(_folder).SetViewed(@"C:\Repo", "b", Change("a.txt"), true);

        var store = new LocalStore(_folder);
        Assert.True(store.IsViewed(@"c:\repo", "b", Change("a.txt")));
        Assert.False(store.IsViewed(@"C:\Repo", "other", Change("a.txt")));
        Assert.False(store.IsViewed(@"C:\Repo", "b", Change("a.txt", id: "2")));

        store.SetViewed(@"C:\Repo", "b", Change("a.txt"), false);
        Assert.False(new LocalStore(_folder).IsViewed(@"C:\Repo", "b", Change("a.txt")));
    }

    [Fact]
    public void Damaged_settings_fall_back_to_defaults_and_are_kept_aside()
    {
        File.WriteAllText(System.IO.Path.Combine(_folder, "settings.json"), "{ nope");
        Assert.True(new LocalStore(_folder).LoadSettings().SideBySide);
        Assert.True(File.Exists(System.IO.Path.Combine(_folder, "settings.json.broken")));
    }
}
