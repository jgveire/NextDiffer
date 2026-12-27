namespace NextDiffer.Core;

public static class RepositoryScanner
{
    private const int MaxDepth = 3;

    /// <summary>Finds clones and linked worktrees below the root, without descending into a repository.</summary>
    public static IReadOnlyList<RepositoryInfo> Scan(string root)
    {
        var found = new List<RepositoryInfo>();
        if (Directory.Exists(root)) Visit(new DirectoryInfo(root), 0);
        return found.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

        void Visit(DirectoryInfo directory, int depth)
        {
            var git = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                var name = depth == 0 ? directory.Name : Path.GetRelativePath(root, directory.FullName);
                found.Add(new RepositoryInfo(name, directory.FullName));
                return;
            }

            if (depth == MaxDepth) return;
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
            };
            foreach (var child in directory.EnumerateDirectories("*", options))
                if (child.Name != "node_modules") Visit(child, depth + 1);
        }
    }
}
