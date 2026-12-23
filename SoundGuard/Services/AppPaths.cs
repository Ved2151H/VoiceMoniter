using System.IO;

namespace SoundGuard.Services;

/// <summary>Single source for local data locations. Nothing here touches the network.</summary>
public static class AppPaths
{
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundGuard");

    public static string SettingsPath => Path.Combine(DataFolder, "settings.json");
    public static string DatabasePath => Path.Combine(DataFolder, "soundguard.db");
    public static string ErrorLogPath => Path.Combine(DataFolder, "error.log");

    public static void EnsureDataFolder()
    {
        try { Directory.CreateDirectory(DataFolder); } catch { }
    }
}
