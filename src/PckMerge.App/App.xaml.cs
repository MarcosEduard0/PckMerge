using System.IO;
using System.Windows;
using System.Windows.Media;
using PckMerge.Core;
using PckMerge.Infrastructure;

namespace PckMerge.App;

public partial class App : Application
{
    public bool Dark { get; private set; }
    public UserPreferences Preferences { get; private set; } = new();
    string Settings => Environment.GetEnvironmentVariable("PCKMERGE_SETTINGS_FILE") is { Length: > 0 } custom
        ? Path.GetFullPath(custom)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PckMerge", "settings.json");
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            Preferences = PreferencesStore.Load(Settings, MergeService.DefaultRoot);
            SetTheme(Preferences.Dark, false);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
    public void SetTheme(bool dark, bool save = true)
    {
        Dark = dark;
#pragma warning disable WPF0001
        ThemeMode = dark ? System.Windows.ThemeMode.Dark : System.Windows.ThemeMode.Light;
#pragma warning restore WPF0001
        foreach (var (key, color) in new[] {
            ("BackgroundBrush", dark ? "#171B22" : "#F2F5FA"), ("PanelBrush", dark ? "#232934" : "#FFFFFF"),
            ("TextBrush", dark ? "#EAF0FA" : "#17263A"), ("MutedBrush", dark ? "#A6B4C8" : "#56677C"),
            ("EdgeBrush", dark ? "#3A4352" : "#CCD6E3"), ("InputBrush", dark ? "#1B2029" : "#F5F8FC"),
            ("SelectionBrush", dark ? "#21496D" : "#D9EBFF"), ("AlternateBrush", dark ? "#262D39" : "#F5F8FC") })
            Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        Preferences.Dark = dark;
        if (save) PreferencesStore.Save(Settings, Preferences);
    }
    public void RememberInputs(InputPaths paths)
    {
        Preferences.LastInputs = paths;
        PreferencesStore.Save(Settings, Preferences);
    }
}
