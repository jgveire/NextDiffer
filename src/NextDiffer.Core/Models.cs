namespace NextDiffer.Core;

public enum ChangeKind { Added, Modified, Deleted, Renamed }

public sealed record RepositoryInfo(string Name, string Path);

/// <param name="RefName">Full ref name, so it can never be mistaken for a tag or an option.</param>
public sealed record BranchInfo(string RefName, string Name, bool IsRemote, bool IsCheckedOut, DateTimeOffset Date);

public sealed record BaseBranch(string RefName, string Name);

public sealed record CommitInfo(string Sha, string? ParentSha, string Subject, string Author, DateTimeOffset Date)
{
    public string ShortSha => Sha[..8];
}

/// <summary>The two sides of a comparison. <see cref="NewTree"/> is null for the working tree.</summary>
public sealed record Comparison(string OldTree, string? NewTree)
{
    public bool IsWorkingTree => NewTree is null;
}

public sealed record FileChange(
    ChangeKind Kind,
    string Path,
    string? OldPath,
    GitObject? Old,
    GitObject? New,
    int Added,
    int Removed,
    bool IsBinary)
{
    /// <summary>Identifies this exact change; it differs as soon as either side changes.</summary>
    public string Fingerprint => $"{Path}|{Old?.Id}|{New?.Id}";
}

/// <param name="InWorkingTree">True when the content must be read from disk instead of the object database.</param>
public sealed record GitObject(string Id, string Mode, bool InWorkingTree = false)
{
    public bool IsSubmodule => Mode == "160000";
    public bool IsSymlink => Mode == "120000";
}

public sealed record FileContents(string Old, string New, bool IsBinary, bool IsTooLarge);

public sealed class GitException(string message) : Exception(message);
