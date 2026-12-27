using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace WolfEQ.Services.SystemEq;

/// <summary>
/// Listens for default playback device changes through IMMNotificationClient. Nothing touches COM
/// until <see cref="Start"/>. Start and Stop belong on the same (UI) thread.
/// </summary>
public sealed class WindowsDefaultOutputWatcher : IDefaultOutputWatcher, IMMNotificationClient
{
    // Kept alive while registered: releasing the enumerator drops the registration.
    private MMDeviceEnumerator? _enumerator;

    public event Action? DefaultOutputChanged;

    public bool Start()
    {
        if (_enumerator is not null)
        {
            return true;
        }

        MMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = new MMDeviceEnumerator();
            if (enumerator.RegisterEndpointNotificationCallback(this) >= 0)
            {
                _enumerator = enumerator;
                return true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Default output notifications are unavailable: {ex.Message}");
        }

        enumerator?.Dispose();
        return false;
    }

    public void Stop()
    {
        if (_enumerator is not { } enumerator)
        {
            return;
        }

        _enumerator = null;
        try
        {
            enumerator.UnregisterEndpointNotificationCallback(this);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Default output notifications could not be stopped: {ex.Message}");
        }

        enumerator.Dispose();
    }

    public void Dispose() => Stop();

    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        // The id is not passed on: by the time the burst settles only the current default matters.
        if (flow == DataFlow.Render && role == Role.Multimedia)
        {
            DefaultOutputChanged?.Invoke();
        }
    }

    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) { }
    void IMMNotificationClient.OnDeviceRemoved(string deviceId) { }
    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
}
