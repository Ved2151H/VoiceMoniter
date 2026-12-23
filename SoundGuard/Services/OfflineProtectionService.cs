using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SoundGuard.Services;

public enum OfflineProtectionState
{
    Protected,
    NotSetUp,
    StalePath,
    FirewallOff,
    Unknown,
    Cancelled,
    Failed,
}

public sealed class OfflineProtectionResult
{
    public OfflineProtectionState State { get; init; }
    public string StatusText { get; init; } = "";
    public string ActionLabel { get; init; } = "Set up offline protection";
    public string Detail { get; init; } = "";
    public bool IsGreen => State == OfflineProtectionState.Protected;
}

/// <summary>
/// Local-only firewall status and setup. Calls the shared PowerShell verifier/setup script
/// (setup\Install-OfflineProtection.ps1) next to the executable. No network access.
/// </summary>
public sealed class OfflineProtectionService
{
    public const string RuleName = "SoundGuard (Block Outbound)";
    public const string RuleGroup = "SoundGuard";
    private const string ScriptName = "Install-OfflineProtection.ps1";

    public string CurrentExePath => Environment.ProcessPath ?? "";
    public string ScriptPath => Path.Combine(AppContext.BaseDirectory, "setup", ScriptName);

    public static string TextFor(OfflineProtectionState state, string? reason = null) => state switch
    {
        OfflineProtectionState.Protected => "Outbound network blocked by Windows Firewall (Domain, Private, Public).",
        OfflineProtectionState.NotSetUp => "Offline protection not verified — outbound network is not blocked by Windows Firewall.",
        OfflineProtectionState.StalePath => "Offline protection not verified for this copy of SoundGuard — the firewall rule targets another path.",
        OfflineProtectionState.FirewallOff => "Windows Firewall is off — outbound network is not blocked.",
        OfflineProtectionState.Cancelled => "Offline protection not verified — setup was cancelled. Outbound network is not blocked by Windows Firewall.",
        OfflineProtectionState.Failed => "Offline protection not verified — setup failed." + (string.IsNullOrWhiteSpace(reason) ? "" : " " + reason),
        _ => "Offline protection not verified — status could not be read.",
    };

    public static string ActionLabelFor(OfflineProtectionState state) => state switch
    {
        OfflineProtectionState.Protected => "Verify offline protection",
        OfflineProtectionState.StalePath or OfflineProtectionState.FirewallOff => "Repair offline protection",
        _ => "Set up offline protection",
    };

    public static OfflineProtectionResult Make(OfflineProtectionState state, string? reason = null) => new()
    {
        State = state,
        StatusText = TextFor(state, reason),
        ActionLabel = ActionLabelFor(state),
        Detail = reason ?? "",
    };

    /// <summary>Read-only verification (no elevation). Never throws.</summary>
    public async Task<OfflineProtectionResult> VerifyAsync()
    {
        if (!File.Exists(ScriptPath))
        {
            return Make(OfflineProtectionState.Unknown, "The verification script was not found next to the application.");
        }

        string resultFile = Path.Combine(Path.GetTempPath(), "soundguard-verify-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{ScriptPath}\" -VerifyOnly -ProgramPath \"{CurrentExePath}\" -Json -ResultFile \"{resultFile}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process? proc = Process.Start(psi);
            if (proc == null) return Make(OfflineProtectionState.Unknown, "Could not start the verifier.");
            Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> errTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try
            {
                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return Make(OfflineProtectionState.Unknown, "Verification timed out.");
            }
            await Task.WhenAll(outTask, errTask).ConfigureAwait(false);

            OfflineProtectionResult? parsed = TryReadResult(resultFile);
            if (parsed != null)
            {
                if (proc.ExitCode == 2) return Make(OfflineProtectionState.Cancelled);
                return parsed;
            }
            return Make(StateFromExitCode(proc.ExitCode), "Verification returned no result.");
        }
        catch (Exception ex)
        {
            return Make(OfflineProtectionState.Unknown, ex.Message);
        }
        finally
        {
            try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }
        }
    }

    /// <summary>Runs the elevated setup/repair script (one UAC prompt). Never throws.</summary>
    public async Task<OfflineProtectionResult> RunSetupAsync()
    {
        if (!File.Exists(ScriptPath))
        {
            return Make(OfflineProtectionState.Failed, "The setup script was not found next to the application.");
        }

        string resultFile = Path.Combine(Path.GetTempPath(), "soundguard-setup-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{ScriptPath}\" -ProgramPath \"{CurrentExePath}\" -Json -ResultFile \"{resultFile}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };

            Process? proc;
            try
            {
                proc = Process.Start(psi);
            }
            catch (Win32Exception wex)
            {
                if (wex.NativeErrorCode == 1223) return Make(OfflineProtectionState.Cancelled);
                return Make(OfflineProtectionState.Failed, wex.Message);
            }
            if (proc == null) return Make(OfflineProtectionState.Failed, "Could not start the setup process.");

            using (proc)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                try
                {
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return Make(OfflineProtectionState.Failed, "Setup timed out.");
                }

                if (proc.ExitCode == 2) return Make(OfflineProtectionState.Cancelled);
                OfflineProtectionResult? parsed = TryReadResult(resultFile);
                if (parsed != null) return parsed;
                return Make(StateFromExitCode(proc.ExitCode), "Setup returned no result.");
            }
        }
        catch (Exception ex)
        {
            return Make(OfflineProtectionState.Failed, ex.Message);
        }
        finally
        {
            try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }
        }
    }

    private static OfflineProtectionResult? TryReadResult(string resultFile)
    {
        try
        {
            if (!File.Exists(resultFile)) return null;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(resultFile));
            JsonElement root = doc.RootElement;
            string result = root.TryGetProperty("result", out JsonElement r) ? r.GetString() ?? "" : "";
            string reason = root.TryGetProperty("reason", out JsonElement rs) ? rs.GetString() ?? "" : "";
            OfflineProtectionState state = result switch
            {
                "Protected" => OfflineProtectionState.Protected,
                "NotSetUp" => OfflineProtectionState.NotSetUp,
                "StalePath" => OfflineProtectionState.StalePath,
                "FirewallOff" => OfflineProtectionState.FirewallOff,
                "Failed" => OfflineProtectionState.Failed,
                _ => OfflineProtectionState.Unknown,
            };
            return Make(state, reason);
        }
        catch
        {
            return null;
        }
    }

    private static OfflineProtectionState StateFromExitCode(int exitCode) => exitCode switch
    {
        0 => OfflineProtectionState.Protected,
        2 => OfflineProtectionState.Cancelled,
        3 => OfflineProtectionState.FirewallOff,
        4 => OfflineProtectionState.StalePath,
        _ => OfflineProtectionState.Unknown,
    };
}
