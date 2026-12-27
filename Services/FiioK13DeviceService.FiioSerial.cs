using System.IO;
using System.IO.Ports;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using WolfEQ.Models;

namespace WolfEQ.Services;

public sealed partial class FiioK13DeviceService
{
    private const int FiioSerialBaudRate = 57600;
    private const ushort FiioVendorId = 0x2972;
    // Longer than any real reply; a damaged length byte must not make the parser wait for data that never comes.
    private const int MaxFiioDataLength = 64;

    // HID devices are driven through the handle already opened. The K15 is only identified over HID;
    // its commands go to the serial port, wrapped to look like the same HID reports.
    private Stream OpenTransport(SafeFileHandle handle, int bufferSize)
    {
        var profile = SelectedProfile;
        if (!profile.UsesFiioSerial)
        {
            return new FileStream(handle, FileAccess.ReadWrite, bufferSize, isAsync: true);
        }

        handle.Dispose();
        var ports = FindUsbSerialPorts();
        var matches = ports.Where(port => port.LooksLikeFiioDsp).ToArray();
        var log = ports.Select(port => $"Serial port {port.PortName}: {port.VidPid} {port.FriendlyName}").ToList();
        if (matches.Length == 0)
        {
            throw new K13DspVerificationException(
                $"{profile.DisplayName} takes its EQ through its USB serial port. Connect the USB cable for that port to this PC, then try again.", log);
        }

        if (matches.Length > 1)
        {
            // Never guess: the same USB serial chip is used in other gadgets.
            throw new K13DspVerificationException(
                $"More than one matching serial port was found ({string.Join(", ", matches.Select(port => port.PortName))}). Unplug other USB serial devices, then try again.", log);
        }

        try
        {
            return new FiioSerialReportStream(matches[0].PortName, profile.ReportId);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new K13DspVerificationException(
                $"Could not open {matches[0].PortName}. Close FiiO's web control or other serial apps, then try again.", log, ex);
        }
    }

    /// <summary>
    /// The K15's USB serial chip is also used in other gadgets, so something must answer like a FiiO device before
    /// anything is written to that port. HID devices are already identified by their USB ID.
    /// </summary>
    private async Task RequireSerialReplyAsync(Stream stream, int inputReportLength, int outputReportLength,
        List<string> transportLog, CancellationToken cancellationToken)
    {
        if (!SelectedProfile.UsesFiioSerial) return;
        try
        {
            await SendGetAsync(stream, inputReportLength, outputReportLength, CmdEqCount, [], transportLog, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"{SelectedProfile.DisplayName} did not answer on its serial port, so nothing was written. Check its serial cable and power.", ex);
        }
    }

    // Some K15 units show their USB device but no HID interface under it, so HID enumeration never sees them.
    // The commands go over serial anyway, so the connected USB device is enough to identify it.
    private void AddSerialOnlyCandidates(List<HidDeviceCandidate> candidates)
    {
        foreach (var profile in FiioDeviceProfiles.All.Where(p => p.UsesFiioSerial && p.ProductId is not null))
        {
            if (candidates.Any(c => c.VendorId == FiioVendorId && profile.HasProductId(c.ProductId)
                && c.InterfaceNumber == profile.HidInterfaceNumber))
            {
                continue;
            }

            // With only the serial cable there is no FiiO USB ID to go by. The bridge chip is shared with other
            // gadgets, so this applies only when the user has picked this model and exactly one such port exists.
            var instanceId = FindPresentUsbDevice(FiioVendorId, profile.ProductId!.Value);
            if (instanceId is null && SelectedProfile.Id == profile.Id && FindUsbSerialPorts().Count(port => port.LooksLikeFiioDsp) == 1)
            {
                instanceId = $@"USB\VID_{FiioVendorId:X4}&PID_{profile.ProductId.Value:X4}&MI_{profile.HidInterfaceNumber:D2}\SERIAL";
            }

            if (instanceId is not null)
            {
                candidates.Add(new HidDeviceCandidate(instanceId, FiioVendorId, profile.ProductId, null,
                    (ushort?)profile.HidInterfaceNumber, "FiiO", profile.DisplayName, null, null, null, null, null, null, null));
            }
        }
    }

    private static string? FindPresentUsbDevice(ushort vendorId, ushort productId)
    {
        var prefix = $"VID_{vendorId:X4}&PID_{productId:X4}";
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            foreach (var id in usb?.GetSubKeyNames() ?? [])
            {
                if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                using var device = usb!.OpenSubKey(id);
                foreach (var instance in device?.GetSubKeyNames() ?? [])
                {
                    var instanceId = $@"USB\{id}\{instance}";
                    if (IsDevicePresent(instanceId)) return instanceId;
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Without USB details the device stays undetected.
        }

        return null;
    }

    // A serial-only unit has no HID interface to open; NUL gives a handle that OpenTransport just closes.
    private string HandlePath(HidDeviceCandidate candidate)
        => SelectedProfile.UsesFiioSerial ? "NUL" : candidate.DevicePath;

    /// <summary>Takes one command frame out of a HID-style report (report ID, frame, zero padding).</summary>
    internal static byte[] FiioFrameFromReport(ReadOnlySpan<byte> report)
        => report.Slice(1, 8 + report[6]).ToArray();

    /// <summary>Takes the first complete reply frame (BB 0B or AA 0A ... EE) out of the received bytes.</summary>
    internal static byte[]? TakeFiioFrame(List<byte> received)
    {
        while (received.Count >= 2)
        {
            if (!(received[0] == 0xBB && received[1] == 0x0B) && !(received[0] == 0xAA && received[1] == 0x0A))
            {
                received.RemoveAt(0);
                continue;
            }

            if (received.Count < 6) return null;
            if (received[5] > MaxFiioDataLength)
            {
                received.RemoveAt(0);
                continue;
            }

            if (received.Count < 8 + received[5]) return null;
            var length = 8 + received[5];
            if (received[length - 1] != 0xEE)
            {
                received.RemoveAt(0);
                continue;
            }

            var frame = received.GetRange(0, length).ToArray();
            received.RemoveRange(0, length);
            return frame;
        }

        return null;
    }

    private sealed class FiioSerialReportStream : Stream
    {
        private readonly SerialPort _port;
        private readonly byte _reportId;
        private readonly List<byte> _received = [];

        public FiioSerialReportStream(string portName, byte reportId)
        {
            _reportId = reportId;
            // DTR and RTS stay off so opening the port cannot reset another device.
            _port = new SerialPort(portName, FiioSerialBaudRate, Parity.None, 8, StopBits.One)
            {
                DtrEnable = false, RtsEnable = false, WriteTimeout = 2000
            };
            _port.Open();
            _port.DiscardInBuffer();
        }

        // A pulled cable surfaces as different exceptions; callers handle IOException.
        private static T OnPort<T>(Func<T> action)
        {
            try { return action(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
            {
                throw new IOException("The serial connection was lost. Check the cable, then try again.", ex);
            }
        }

        private static void OnPort(Action action) => OnPort(() => { action(); return true; });

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = FiioFrameFromReport(buffer.Span);
            OnPort(() => _port.Write(frame, 0, frame.Length));
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TakeFiioFrame(_received) is { } frame)
                {
                    var count = Math.Min(frame.Length, buffer.Length - 1);
                    buffer.Span[0] = _reportId;
                    frame.AsSpan(0, count).CopyTo(buffer.Span[1..]);
                    return count + 1;
                }

                var available = OnPort(() => _port.BytesToRead);
                if (available > 0)
                {
                    var chunk = new byte[available];
                    var read = OnPort(() => _port.Read(chunk, 0, available));
                    _received.AddRange(chunk.AsSpan(0, read));
                }
                else
                {
                    await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() { }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _port.Dispose();
            base.Dispose(disposing);
        }
    }
}
