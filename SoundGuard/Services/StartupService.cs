using System.Reflection;
using Microsoft.Win32;

using System.IO;

namespace SoundGuard.Services;

/// <summary>Current user's Startup registry entry (HKCU\Software\Microsoft\Windows\CurrentVersion\Run). No admin rights.</summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SoundGuard";

    /// <summary>Argument added to the startup command so the app starts minimized.</summary>
    public const string MinimizedArgument = "--minimized";

    /// <summary>The command line that starts this build of SoundGuard when Windows opens.</summary>
    public static string GetCommandLine()
    {
        string? exe = Environment.ProcessPath;
        string dll = Assembly.GetEntryAssembly()?.Location ?? "";
        string command;
        if (!string.IsNullOrEmpty(exe) &&
            Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(dll))
        {
            command = $"\"{exe}\" \"{dll}\"";
        }
        else
        {
            command = exe != null ? $"\"{exe}\"" : "";
        }
        return command.Length > 0 ? command + " " + MinimizedArgument : "";
    }

    public static string? GetRegisteredValue()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsEnabled()
    {
        string? value = GetRegisteredValue();
        if (string.IsNullOrWhiteSpace(value)) return false;
        string exe = ExtractExecutable(value);
        return exe.Length > 0 && File.Exists(exe);
    }

    public static bool Enable()
    {
        try
        {
            string command = GetCommandLine();
            if (command.Length == 0) return false;
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            key.SetValue(ValueName, command, RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool Disable()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Repair a stale entry when the setting is on.</summary>
    public static void SyncIfEnabled(bool settingEnabled)
    {
        if (!settingEnabled) return;
        string? current = GetRegisteredValue();
        if (!string.Equals(current, GetCommandLine(), StringComparison.Ordinal))
        {
            Enable();
        }
    }

    private static string ExtractExecutable(string commandLine)
    {
        string trimmed = commandLine.Trim();
        if (trimmed.StartsWith('"'))
        {
            int end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : "";
        }
        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }
}
