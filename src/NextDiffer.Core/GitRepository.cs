using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NextDiffer.Core;

public sealed class GitRepository(string path)
{
    public const int LargeFileBytes = 512 * 1024;
    private const string RemotePrefix = "refs/remotes/origin/";
    private const string LocalPrefix = "refs/heads/";

    private readonly GitRunner _git = new(path);

    public string Path => _git.WorkingDirectory;

    /// <summary>Updates only the origin/* references. Nothing is pruned, so no reference disappears.</summary>
    public Task FetchAsync(bool allowPrompt, CancellationToken ct = default) =>
        _git.NetworkAsync(allowPrompt, ct, "fetch", "origin", "--no-tags", "--no-write-fetch-head",
            "--no-recurse-submodules", "--no-auto-maintenance", "--quiet");

    public async Task<bool> HasOriginAsync(CancellationToken ct = default) =>
        await _git.TryTextAsync(ct, "remote", "get-url", "origin") is not null;

    /// <summary>The folder with branches and commits, which linked worktrees share.</summary>
    public Task<string> GetGitDirectoryAsync(CancellationToken ct = default) =>
        TrimmedAsync(ct, "rev-parse", "--path-format=absolute", "--git-common-dir");

    public async Task<IReadOnlyList<BranchInfo>> GetBranchesAsync(CancellationToken ct = default)
    {
        var output = await _git.TextAsync(ct, "for-each-ref", "--sort=-committerdate",
            "--format=%(refname)%00%(HEAD)%00%(committerdate:unix)%00%(symref)", "refs/heads", "refs/remotes/origin");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\0'))
            .Where(f => f[3].Length == 0)
            .Select(f =>
            {
                var remote = f[0].StartsWith(RemotePrefix, StringComparison.Ordinal);
                return new BranchInfo(f[0], ShortName(f[0]), remote, f[1] == "*", ParseUnix(f[2]));
            })
            .OrderBy(b => b.IsRemote)
            .ToList();
    }

    /// <summary>Resolves the override if it still exists, else origin's default branch, else main/master.</summary>
    public async Task<BaseBranch?> GetBaseAsync(string? overrideRef, CancellationToken ct = default)
    {
        var originHead = await _git.TryTextAsync(ct, "symbolic-ref", "--quiet", RemotePrefix + "HEAD");
        string?[] candidates =
        [
            overrideRef, originHead,
            RemotePrefix + "main", RemotePrefix + "master", LocalPrefix + "main", LocalPrefix + "master",
        ];
        foreach (var candidate in candidates)
            if (!string.IsNullOrEmpty(candidate) && await ResolveAsync(candidate, ct) is not null)
                return new BaseBranch(candidate, ShortName(candidate));
        return null;
    }

    public Task<string?> ResolveAsync(string refName, CancellationToken ct = default) =>
        _git.TryTextAsync(ct, "rev-parse", "--verify", "--quiet", "--end-of-options", refName + "^{commit}");

    /// <summary>Everything the branch changed since it split from the base, as a pull request shows it.</summary>
    public async Task<Comparison> CompareBranchAsync(string baseRef, string branchRef, CancellationToken ct = default)
    {
        var mergeBase = await _git.TryTextAsync(ct, "merge-base", baseRef, branchRef)
            ?? throw new GitException($"{ShortName(branchRef)} and {ShortName(baseRef)} have no common history.");
        var tip = await ResolveAsync(branchRef, ct)
            ?? throw new GitException($"Branch {ShortName(branchRef)} no longer exists.");
        return new Comparison(mergeBase, tip);
    }

    public async Task<Comparison> CompareCommitAsync(CommitInfo commit, CancellationToken ct = default) =>
        new(commit.ParentSha ?? await EmptyTreeAsync(ct), commit.Sha);

    public async Task<Comparison> CompareWorkingTreeAsync(CancellationToken ct = default) =>
        new(await ResolveAsync("HEAD", ct) ?? await EmptyTreeAsync(ct), null);

    /// <summary>The branch's own commits, newest first. Merge commits are compared with their first parent.</summary>
    public async Task<IReadOnlyList<CommitInfo>> GetCommitsAsync(
        string baseRef, string branchRef, CancellationToken ct = default)
    {
        var output = await _git.TextAsync(ct, "log", "-z", "--no-show-signature",
            "--format=%H%x1f%P%x1f%an%x1f%ct%x1f%s", $"{baseRef}..{branchRef}", "--");
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(record => record.Split('\x1f', 5))
            .Select(f => new CommitInfo(
                f[0], f[1].Length == 0 ? null : f[1].Split(' ')[0], f[4].TrimEnd('\n'), f[2], ParseUnix(f[3])))
            .ToList();
    }

    public async Task<IReadOnlyList<FileChange>> GetChangesAsync(Comparison comparison, CancellationToken ct = default)
    {
        List<string> args =
        [
            "diff", "--raw", "--numstat", "-z", "--no-abbrev", "--find-renames",
            "--no-ext-diff", "--no-textconv", "--no-color", "--no-relative", comparison.OldTree,
        ];
        if (comparison.NewTree is not null) args.Add(comparison.NewTree);
        args.Add("--");
        var changes = DiffParser.Parse(await _git.TextAsync(ct, [.. args]), comparison.IsWorkingTree);
        if (!comparison.IsWorkingTree) return changes;

        // Git reports no object id for files on disk, so use a hash of the content to notice later edits.
        for (var i = 0; i < changes.Count; i++)
            if (changes[i].New is { IsSubmodule: false } side)
                changes[i] = changes[i] with { New = side with { Id = Hash(ReadFromDisk(changes[i].Path)) } };

        var untracked = await _git.TextAsync(ct, "ls-files", "--others", "--exclude-standard", "-z");
        foreach (var file in untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (file.EndsWith('/')) continue; // a nested repository
            var bytes = ReadFromDisk(file);
            var binary = LooksBinary(bytes);
            changes.Add(new FileChange(ChangeKind.Added, file, null, null,
                new GitObject(Hash(bytes), "100644", true), binary ? 0 : CountLines(bytes), 0, binary));
        }

        return changes;
    }

    public async Task<FileContents> GetContentsAsync(FileChange change, bool allowLarge, CancellationToken ct = default)
    {
        if (change.IsBinary) return new FileContents("", "", true, false);

        var sides = await Task.WhenAll(
            ReadAsync(change.Old, change.OldPath ?? change.Path, ct), ReadAsync(change.New, change.Path, ct));
        if (sides.Any(LooksBinary)) return new FileContents("", "", true, false);
        if (!allowLarge && sides.Any(s => s.Length > LargeFileBytes)) return new FileContents("", "", false, true);
        return new FileContents(Decode(sides[0]), Decode(sides[1]), false, false);
    }

    private async Task<byte[]> ReadAsync(GitObject? side, string file, CancellationToken ct)
    {
        if (side is null) return [];
        if (side.IsSubmodule) return Encoding.UTF8.GetBytes($"Subproject commit {side.Id}\n");
        return side.InWorkingTree ? ReadFromDisk(file) : await _git.BytesAsync(ct, "cat-file", "blob", side.Id);
    }

    private byte[] ReadFromDisk(string file)
    {
        var info = new FileInfo(System.IO.Path.Combine(Path, file));
        try
        {
            // Like git, show where a link points instead of reading what may lie outside the repository.
            if (info.LinkTarget is { } target) return Encoding.UTF8.GetBytes(target);
            using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Encoding.UTF8.GetBytes($"[Could not read this file: {e.Message}]");
        }
    }

    private Task<string> EmptyTreeAsync(CancellationToken ct) => TrimmedAsync(ct, "hash-object", "-t", "tree", "--stdin");

    private async Task<string> TrimmedAsync(CancellationToken ct, params string[] args) =>
        (await _git.TextAsync(ct, args)).Trim();

    private static string ShortName(string refName) =>
        refName.StartsWith(LocalPrefix, StringComparison.Ordinal) ? refName[LocalPrefix.Length..]
        : refName.StartsWith("refs/remotes/", StringComparison.Ordinal) ? refName["refs/remotes/".Length..]
        : refName;

    private static DateTimeOffset ParseUnix(string value) =>
        DateTimeOffset.FromUnixTimeSeconds(long.Parse(value, CultureInfo.InvariantCulture)).ToLocalTime();

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static bool LooksBinary(byte[] bytes) => bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0);

    private static int CountLines(byte[] bytes) =>
        bytes.Length == 0 ? 0 : bytes.AsSpan().Count((byte)'\n') + (bytes[^1] == '\n' ? 0 : 1);

    private static string Decode(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        if (span.StartsWith(Encoding.UTF8.Preamble)) span = span[3..];
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(span);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(span); // older Windows source files
        }
    }
}
