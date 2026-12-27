using System.Text.Json;

namespace NextDiffer.Core;

public sealed class AppSettings
{
    public string RootFolder { get; set; } = @"C:\DEV";
    public string? LastRepository { get; set; }
    public bool SideBySide { get; set; } = true;
    public bool IgnoreWhitespace { get; set; }
    public double TreeWidth { get; set; } = 320;

    /// <summary>Base branch chosen by the user, per repository path.</summary>
    public Dictionary<string, string> BaseOverrides { get; set; } = [];
}

/// <summary>Stores settings and viewed marks as JSON files in one folder.</summary>
public sealed class LocalStore(string folder)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private Dictionary<string, HashSet<string>>? _viewed;

    public static LocalStore Default => new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NextDiffer"));

    public string Folder { get; } = folder;

    public AppSettings LoadSettings() => Load<AppSettings>("settings.json");

    public void SaveSettings(AppSettings settings) => Save("settings.json", settings);

    public bool IsViewed(string repository, string branch, FileChange change) =>
        Viewed.TryGetValue(Key(repository, branch), out var marks) && marks.Contains(change.Fingerprint);

    public void SetViewed(string repository, string branch, FileChange change, bool viewed)
    {
        var key = Key(repository, branch);
        if (!Viewed.TryGetValue(key, out var marks)) Viewed[key] = marks = [];
        if (viewed) marks.Add(change.Fingerprint);
        else marks.Remove(change.Fingerprint);
        if (marks.Count == 0) Viewed.Remove(key);
        Save("viewed.json", Viewed);
    }

    private Dictionary<string, HashSet<string>> Viewed =>
        _viewed ??= Load<Dictionary<string, HashSet<string>>>("viewed.json");

    private static string Key(string repository, string branch) => $"{repository.ToLowerInvariant()}|{branch}";

    private T Load<T>(string file) where T : new()
    {
        var path = System.IO.Path.Combine(Folder, file);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T() : new T();
        }
        catch (JsonException)
        {
            File.Move(path, path + ".broken", overwrite: true);
            return new T();
        }
    }

    private void Save<T>(string file, T value)
    {
        Directory.CreateDirectory(Folder);
        var path = System.IO.Path.Combine(Folder, file);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
