using System.Globalization;

namespace NextDiffer.Core;

/// <summary>Parses the output of <c>git diff --raw --numstat -z --no-abbrev</c>.</summary>
internal static class DiffParser
{
    public static List<FileChange> Parse(string output, bool newSideIsWorkingTree)
    {
        var tokens = output.Split('\0');
        var changes = new Dictionary<string, FileChange>(StringComparer.Ordinal);

        for (var i = 0; i < tokens.Length && tokens[i].Length > 0; i++)
        {
            if (tokens[i][0] == ':')
            {
                // :oldmode newmode oldsha newsha status NUL path [NUL newpath]
                var fields = tokens[i][1..].Split(' ');
                var status = fields[4][0];
                var first = tokens[++i];
                var path = status is 'R' or 'C' ? tokens[++i] : first;
                if (status == 'U' && changes.ContainsKey(path)) continue;

                var kind = status switch
                {
                    'A' or 'C' => ChangeKind.Added,
                    'D' => ChangeKind.Deleted,
                    'R' => ChangeKind.Renamed,
                    _ => ChangeKind.Modified,
                };
                changes[path] = new FileChange(
                    kind,
                    path,
                    kind == ChangeKind.Renamed ? first : null,
                    kind == ChangeKind.Added ? null : new GitObject(fields[2], fields[0]),
                    kind == ChangeKind.Deleted ? null : new GitObject(fields[3], fields[1], newSideIsWorkingTree),
                    0, 0, false);
            }
            else
            {
                // added TAB removed TAB path, or an empty path followed by NUL old NUL new
                var fields = tokens[i].Split('\t', 3);
                var path = fields[2];
                if (path.Length == 0)
                {
                    path = tokens[i + 2];
                    i += 2;
                }

                if (!changes.TryGetValue(path, out var change)) continue;
                changes[path] = fields[0] == "-"
                    ? change with { IsBinary = true }
                    : change with
                    {
                        Added = int.Parse(fields[0], CultureInfo.InvariantCulture),
                        Removed = int.Parse(fields[1], CultureInfo.InvariantCulture),
                    };
            }
        }

        return changes.Values.ToList();
    }
}
