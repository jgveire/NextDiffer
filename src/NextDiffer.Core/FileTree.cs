namespace NextDiffer.Core;

/// <summary>A folder (with children) or a changed file.</summary>
public sealed record FileTreeNode(string Name, string Path, FileChange? Change, IReadOnlyList<FileTreeNode> Children);

public static class FileTree
{
    /// <summary>Folders first, then files, both by name. Folders with a single subfolder are joined, like a/b/c.</summary>
    public static IReadOnlyList<FileTreeNode> Build(IEnumerable<FileChange> changes) =>
        Level(changes.Select(c => (c, c.Path.Split('/'))).ToList(), 0, "");

    public static IEnumerable<FileChange> Flatten(IEnumerable<FileTreeNode> nodes) =>
        nodes.SelectMany(n => n.Change is not null ? [n.Change] : Flatten(n.Children));

    public static IEnumerable<FileChange> Filter(
        IEnumerable<FileChange> changes, string? text, IReadOnlySet<ChangeKind> kinds) =>
        changes.Where(c => kinds.Contains(c.Kind)
            && (string.IsNullOrWhiteSpace(text)
                || c.Path.Contains(text.Trim().Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)));

    private static List<FileTreeNode> Level(List<(FileChange Change, string[] Parts)> items, int depth, string prefix)
    {
        var folders = items.Where(i => i.Parts.Length > depth + 1)
            .GroupBy(i => i.Parts[depth], StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var path = prefix + g.Key;
                var children = Level([.. g], depth + 1, path + "/");
                return children is [{ Change: null } only]
                    ? only with { Name = $"{g.Key}/{only.Name}" }
                    : new FileTreeNode(g.Key, path, null, children);
            });
        var files = items.Where(i => i.Parts.Length == depth + 1)
            .OrderBy(i => i.Parts[depth], StringComparer.OrdinalIgnoreCase)
            .Select(i => new FileTreeNode(i.Parts[depth], i.Change.Path, i.Change, []));
        return [.. folders, .. files];
    }
}
