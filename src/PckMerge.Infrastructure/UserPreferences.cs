using System.Text.Json.Serialization;
using PckMerge.Core;

namespace PckMerge.Infrastructure;

public sealed record InputPaths(string Base, string Custom, string Official);
public sealed class UserPreferences
{
    [JsonPropertyName("dark")] public bool Dark { get; set; }
    public InputPaths? LastInputs { get; set; }
}
public static class PreferencesStore
{
    public static UserPreferences Load(string path, string? sessionsRoot = null)
    {
        var preferences = File.Exists(path) ? Data.Load<UserPreferences>(path) : new();
        // Migrate the first version (which stored only the theme) using session metadata.
        // Do not open PCKs, and do not restore cleared fields once LastInputs is explicitly saved.
        if (preferences.LastInputs is null && sessionsRoot is not null && Directory.Exists(sessionsRoot))
        {
            var sessions = Directory.EnumerateDirectories(sessionsRoot).Select(x => Path.Combine(x, "session.json"))
                .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc);
            foreach (var sessionPath in sessions)
            {
                try
                {
                    var session = Data.Load<Session>(sessionPath);
                    if (string.IsNullOrWhiteSpace(session.Base.OriginalPath) || string.IsNullOrWhiteSpace(session.Custom.OriginalPath) ||
                        string.IsNullOrWhiteSpace(session.Official.OriginalPath)) continue;
                    preferences.LastInputs = new(session.Base.OriginalPath, session.Custom.OriginalPath, session.Official.OriginalPath);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                { System.Diagnostics.Debug.WriteLine(ex); }
            }
        }
        return preferences;
    }
    public static void Save(string path, UserPreferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Data.Save(path, preferences);
    }
}
