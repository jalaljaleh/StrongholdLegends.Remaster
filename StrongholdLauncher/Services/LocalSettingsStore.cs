using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using StrongholdLauncher.Core.Models;

namespace StrongholdLauncher.Services;

public sealed class LocalSettingsStore
{
    public static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StrongholdLegendsLauncher");

    private static readonly string SettingsPath = Path.Combine(AppDataDir, "settings.json");

    public LauncherSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var s = JsonSerializer.Deserialize<LauncherSettings>(json);
                if (s != null) return s;
            }
        }
        catch (Exception ex)
        {
            TelemetryService.Instance.LogLocalOnly("warning", "config", "settings_load_error", "Failed to load settings.json; using defaults", ex);
        }

        return new LauncherSettings
        {
            GameInstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games", "Stronghold Legends Definitive Edition")
        };
    }

    public void Save(LauncherSettings settings)
    {
        Directory.CreateDirectory(AppDataDir);
        var tmp = SettingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tmp, json, Encoding.UTF8);
        File.Move(tmp, SettingsPath, overwrite: true);
    }
}
