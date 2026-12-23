using NAudio.CoreAudioApi;

namespace SoundGuard.Audio;

public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

/// <summary>Enumerates capture devices and reports endpoint changes (add/remove/state/default).</summary>
public sealed class AudioDeviceManager : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private MMDeviceNotificationClient? _notifications;
    private bool _disposed;

    /// <summary>Raised on a system audio thread when the device list or the default device changes.</summary>
    public event Action? DevicesChanged;

    public AudioDeviceManager()
    {
        try
        {
            _notifications = _enumerator.CreateNotificationClient(false);
            _notifications.DeviceAdded += OnChanged;
            _notifications.DeviceRemoved += OnChanged;
            _notifications.DeviceStateChanged += OnChanged;
            _notifications.DefaultDeviceChanged += OnChanged;
            _notifications.PropertyValueChanged += OnChanged;
        }
        catch
        {
            _notifications = null;
        }
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        try { DevicesChanged?.Invoke(); } catch { }
    }

    public string? GetDefaultDeviceId()
    {
        try
        {
            if (_enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications, out MMDevice? dev) && dev != null)
            {
                string id = dev.ID;
                dev.Dispose();
                return id;
            }
        }
        catch { }
        try
        {
            if (_enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia, out MMDevice? dev) && dev != null)
            {
                string id = dev.ID;
                dev.Dispose();
                return id;
            }
        }
        catch { }
        return null;
    }

    public List<AudioDeviceInfo> GetDevices()
    {
        var list = new List<AudioDeviceInfo>();
        if (_disposed) return list;
        string? defaultId = GetDefaultDeviceId();
        try
        {
            MMDeviceCollection collection = _enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            for (int i = 0; i < collection.Count; i++)
            {
                MMDevice device = collection[i];
                try
                {
                    list.Add(new AudioDeviceInfo(device.ID, device.FriendlyName, device.ID == defaultId));
                }
                finally
                {
                    device.Dispose();
                }
            }
        }
        catch { }
        return list;
    }

    /// <summary>
    /// Opens a capture device. An empty/null id means "system default" (communications, then multimedia).
    /// Returns null when the device is missing or not active. The caller owns the returned device.
    /// </summary>
    public MMDevice? OpenDevice(string? deviceId)
    {
        if (_disposed) return null;
        try
        {
            MMDevice? device;
            if (string.IsNullOrEmpty(deviceId))
            {
                if (!_enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications, out device) || device == null)
                {
                    if (!_enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia, out device) || device == null)
                    {
                        return null;
                    }
                }
            }
            else
            {
                device = _enumerator.GetDevice(deviceId);
            }

            if (device.State != DeviceState.Active)
            {
                device.Dispose();
                return null;
            }
            return device;
        }
        catch
        {
            return null;
        }
    }

    public bool IsDeviceActive(string deviceId)
    {
        if (_disposed) return false;
        try
        {
            MMDevice device = _enumerator.GetDevice(deviceId);
            try
            {
                return device.State == DeviceState.Active;
            }
            finally
            {
                device.Dispose();
            }
        }
        catch
        {
            return false;
        }
    }

    public static bool LooksLikeBluetooth(string name) =>
        name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Hands Free", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Handsfree", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_notifications != null)
            {
                _notifications.DeviceAdded -= OnChanged;
                _notifications.DeviceRemoved -= OnChanged;
                _notifications.DeviceStateChanged -= OnChanged;
                _notifications.DefaultDeviceChanged -= OnChanged;
                _notifications.PropertyValueChanged -= OnChanged;
                _notifications.Dispose();
            }
        }
        catch { }
        try { _enumerator.Dispose(); } catch { }
    }
}
