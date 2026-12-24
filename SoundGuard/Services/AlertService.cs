using SoundGuard.Models;
using SoundGuard.Views;

namespace SoundGuard.Services;

/// <summary>
/// Owns the floating AlertWindow and the alert rules: notifications switch, cooldown, preview.
/// All members are called on the UI thread.
/// </summary>
public sealed class AlertService : IDisposable
{
    private readonly Func<ApplicationSettings> _settingsProvider;
    private AlertWindow? _window;
    private DateTime? _lastShownLocal;
    private double _loudSeconds;
    private bool _disposed;

    public AlertService(Func<ApplicationSettings> settingsProvider)
    {
        _settingsProvider = settingsProvider;
        try
        {
            // Create the alert window and the first beep in advance so the first alert is not delayed.
            ApplicationSettings settings = settingsProvider();
            AlertBeep.Prepare(settings.BeepSoundIndex, settings.BeepVolumePercent);
            _window = new AlertWindow();
            _window.LoudSecondTick += PlayConfiguredBeep;
        }
        catch
        {
            // Fall back to creating them on first show.
        }
    }

    /// <summary>Builds the beep WAV now, after the sound or volume setting changes.</summary>
    public void PrepareBeep()
    {
        ApplicationSettings settings = _settingsProvider();
        AlertBeep.Prepare(settings.BeepSoundIndex, settings.BeepVolumePercent);
    }

    /// <summary>Local time of the last alert that was shown (also restored from SQLite at startup).</summary>
    public DateTime? LastAlertLocal => _lastShownLocal;

    public void SeedLastAlert(DateTime localTime)
    {
        if (_lastShownLocal == null || localTime > _lastShownLocal) _lastShownLocal = localTime;
    }

    /// <summary>Switch the alert cooldown history to another microphone's last alert time.</summary>
    public void ResetLastAlert(DateTime? localTime)
    {
        _lastShownLocal = localTime;
        _loudSeconds = 0;
    }

    /// <summary>
    /// Raises an alert if notifications are on and the cooldown has passed.
    /// Returns true when the alert was shown (and must be counted).
    /// </summary>
    public bool RaiseAlert(double levelDbfs, double thresholdDbfs, string mode, double aboveSeconds, DateTime nowLocal)
    {
        if (_disposed) return false;
        ApplicationSettings settings = _settingsProvider();
        if (!settings.ShowNotifications) return false;
        if (_lastShownLocal.HasValue &&
            (nowLocal - _lastShownLocal.Value).TotalSeconds < settings.CooldownSeconds)
        {
            return false;
        }

        Show(settings.AlertDurationSeconds);
        _lastShownLocal = nowLocal;
        return true;
    }

    /// <summary>Current continuous loud time, pushed every tick so the alert can show a live seconds counter.</summary>
    public void UpdateLoudSeconds(double seconds)
    {
        _loudSeconds = Math.Max(0, seconds);
        try { _window?.SetLoudSeconds(_loudSeconds); } catch { }
    }

    /// <summary>Shows the alert as a preview. Ignores the cooldown and is not counted.</summary>
    public void Preview()
    {
        if (_disposed) return;
        int duration = Math.Max(1, _settingsProvider().AlertDurationSeconds);
        Show(duration);
    }

    private void Show(int durationSeconds)
    {
        if (_disposed) return;
        try
        {
            if (_window == null)
            {
                _window = new AlertWindow();
                _window.LoudSecondTick += PlayConfiguredBeep;
            }
            // The alert appears with no fade-in, then the cached beep starts at once.
            _window.ShowAlert(durationSeconds);
            _window.SetLoudSeconds(_loudSeconds);
        }
        catch { }

        // Starts the sound in this same call (no worker thread), so alert and sound are in sync.
        PlayConfiguredBeep();
    }

    /// <summary>Plays the selected beep with the selected volume (also used for each counter second).</summary>
    private void PlayConfiguredBeep()
    {
        ApplicationSettings settings = _settingsProvider();
        AlertBeep.Play(settings.BeepSoundIndex, settings.BeepVolumePercent);
    }

    public void Close()
    {
        try { _window?.ForceClose(); } catch { }
        _window = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Close();
    }
}
