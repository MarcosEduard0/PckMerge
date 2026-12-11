using System.Text.Json.Serialization;
using PckMerge.Core;

namespace PckMerge.Infrastructure;

public sealed record InputPaths(string Base, string Custom, string Official);
public sealed class UserPreferences
{
    [JsonPropertyName("dark")] public bool Dark { get; set; }
    public InputPaths? LastInputs { get; set; }
    public int PathsVersion { get; set; }
}
public static class PreferencesStore
{
    public static UserPreferences Load(string path, string? sessionsRoot = null)
    {
        var preferences = File.Exists(path) ? Data.Load<UserPreferences>(path) : new();
        // Migrate only the obsolete backup name already stored in settings. Sessions must
        // never choose or replace the user's inputs when the application starts.
        if (preferences.PathsVersion == 0)
        {
            if (preferences.LastInputs is { } inputs) preferences.LastInputs = NormalizeBackup(inputs);
            preferences.PathsVersion = 1;
        }
        return preferences;
    }
    public static InputPaths NormalizeBackup(InputPaths inputs)
    {
        if (string.IsNullOrWhiteSpace(inputs.Base) || string.IsNullOrWhiteSpace(inputs.Official)) return inputs;
        var target = Path.GetFullPath(inputs.Official);
        var stem = Path.ChangeExtension(target, null);
        var dated = "^" + System.Text.RegularExpressions.Regex.Escape(stem) + @"\.\d{8}-\d{9}\.[a-fA-F0-9]{8}\.pck\.bkp$";
        return System.Text.RegularExpressions.Regex.IsMatch(Path.GetFullPath(inputs.Base), dated, System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            ? inputs with { Base = target + ".bkp" } : inputs;
    }
    public static void Save(string path, UserPreferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Data.Save(path, preferences);
    }
}
