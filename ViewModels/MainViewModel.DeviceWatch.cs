using System.Windows.Threading;
using WolfEQ.Services;

namespace WolfEQ.ViewModels;

/// <summary>
/// Notices when a connected USB device goes away (or comes back) while WolfEQ is open. The scan is the same
/// read-only HID metadata scan as Connect and runs on a throwaway service, so it never touches the live one.
/// A short gap (a device re-enumerating after a mode switch) shows "Reconnecting..." instead of "Disconnected".
/// </summary>
public sealed partial class MainViewModel
{
    private const int DeviceWatchMissesBeforeDisconnect = 3;
    private DispatcherTimer? _deviceWatchTimer;
    private bool _deviceWatchBusy;
    private bool _deviceWatchLostDevice;
    private int _deviceWatchMisses;

    private void StartDeviceWatch()
    {
        _deviceWatchTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _deviceWatchTimer.Tick -= DeviceWatchTimerOnTick;
        _deviceWatchTimer.Tick += DeviceWatchTimerOnTick;
        _deviceWatchTimer.Start();
    }

    private async void DeviceWatchTimerOnTick(object? sender, EventArgs e)
    {
        if (_deviceWatchBusy || _deviceBusy || IsSystemEqSelected) return;
        if (!IsDeviceConnected && !_deviceWatchLostDevice) return;
        _deviceWatchBusy = true;
        try
        {
            var probe = new FiioK13DeviceService
            {
                SelectedProfile = SelectedDeviceProfile,
                SelectedDevicePath = _binding.UsbPath,
            };
            var detected = (await probe.DetectUsbAsync()).IsDetected;
            if (_deviceBusy || IsSystemEqSelected) return;

            if (IsDeviceConnected)
            {
                if (detected)
                {
                    if (_deviceWatchMisses > 0) ConnectionText = "Connected";
                    _deviceWatchMisses = 0;
                    return;
                }

                _deviceWatchMisses++;
                if (_deviceWatchMisses < DeviceWatchMissesBeforeDisconnect)
                {
                    ConnectionText = "Reconnecting...";
                    return;
                }

                _deviceWatchMisses = 0;
                _deviceWatchLostDevice = true;
                SetConnectionState(false);
                Status = "Device disconnected. Plug it back in and WolfEQ will reconnect.";
                AddLog("USB device is gone: marked as disconnected.");
            }
            else if (_deviceWatchLostDevice && detected)
            {
                _deviceWatchLostDevice = false;
                await DetectDeviceAsync();
            }
        }
        catch (Exception ex)
        {
            AddLog($"Device watch: {ex.Message}");
        }
        finally
        {
            _deviceWatchBusy = false;
        }
    }
}
