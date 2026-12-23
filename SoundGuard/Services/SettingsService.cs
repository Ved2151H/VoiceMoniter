using System.IO;
using System.Text.Json;
using SoundGuard.Models;

namespace SoundGuard.Services;

/// <summary>Loads, validates and atomically saves %LOCALAPPDATA%\SoundGuard\settings.json.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string DataFolder { get; }
    public string SettingsPath { get; }
    public ApplicationSettings Settings { get; private set; } = new();

    public SettingsService(string? dataFolder = null)
    {
        DataFolder = dataFolder ?? AppPaths.DataFolder;
        SettingsPath = Path.Combine(DataFolder, "settings.json");
    }

    public void Load()
    {
        ApplicationSettings? loaded = null;
        try
        {
            if (File.Exists(SettingsPath))
            {
                loaded = JsonSerializer.Deserialize<ApplicationSettings>(File.ReadAllText(SettingsPath), JsonOptions);
            }
        }
        catch
        {
            loaded = null; // corrupt file: fall back to defaults
        }

        Settings = loaded ?? new ApplicationSettings();
        Settings.Normalize();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            Settings.Normalize();
            string json = JsonSerializer.Serialize(Settings, JsonOptions);
            string tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, SettingsPath, overwrite: true);
        }
        catch { }
    }
}
