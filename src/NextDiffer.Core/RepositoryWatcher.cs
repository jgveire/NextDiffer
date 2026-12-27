namespace NextDiffer.Core;

public enum DiskChange { Files, Git }

/// <summary>Reports changes to files, commits and branches of one repository. Events arrive on a background thread.</summary>
public sealed class RepositoryWatcher : IDisposable
{
    private static readonly string[] BuildFolders = ["bin", "obj", "node_modules", ".vs"];
    private readonly List<FileSystemWatcher> _watchers = [];

    /// <param name="gitDirectory">Lies outside the repository for a linked worktree.</param>
    public RepositoryWatcher(string repository, string gitDirectory)
    {
        repository = Path.GetFullPath(repository);
        gitDirectory = Path.GetFullPath(gitDirectory);
        Watch(repository, Classify);
        if (!gitDirectory.StartsWith(repository + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            Watch(gitDirectory, file => Classify(".git/" + file));
    }

    public event Action<DiskChange>? Changed;

    /// <summary>Returns null for paths that never change what is shown, such as build output and git's own bookkeeping.</summary>
    public static DiskChange? Classify(string relativePath)
    {
        var parts = relativePath.Split('/', '\\');
        if (parts[0] != ".git") return parts.Any(p => BuildFolders.Contains(p, StringComparer.OrdinalIgnoreCase)) ? null : DiskChange.Files;
        if (parts.Length == 1 || parts[^1].EndsWith(".lock", StringComparison.Ordinal)) return null;
        // .git/worktrees/name/HEAD belongs to a linked worktree
        var name = parts[1] == "worktrees" && parts.Length > 3 ? parts[3] : parts[1];
        return name is "HEAD" or "index" or "packed-refs" or "refs" ? DiskChange.Git : null;
    }

    public void Dispose() => _watchers.ForEach(w => w.Dispose());

    private void Watch(string folder, Func<string, DiskChange?> classify)
    {
        var watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        void Report(string? file)
        {
            if (file is not null && classify(file) is { } change) Changed?.Invoke(change);
        }

        watcher.Changed += (_, e) => Report(e.Name);
        watcher.Created += (_, e) => Report(e.Name);
        watcher.Deleted += (_, e) => Report(e.Name);
        watcher.Renamed += (_, e) =>
        {
            Report(e.OldName);
            Report(e.Name);
        };
        // Too many changes at once to list them, so assume that everything may have changed.
        watcher.Error += (_, _) => Changed?.Invoke(DiskChange.Git);
        _watchers.Add(watcher);
        watcher.EnableRaisingEvents = true;
    }
}
