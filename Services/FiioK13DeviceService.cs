using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using WolfEQ.Models;

namespace WolfEQ.Services;

public sealed partial class FiioK13DeviceService
{
    public const int VendorId = 0x2972;
    public const int ExpectedHidInterface = 3;
    public const byte HidReportId = 0x07;
    public const byte HidOutEndpoint = 0x02;
    public const byte HidInEndpoint = 0x83;
    private static readonly HidDeviceId[] SupportedHidDeviceIds =
    [
        new((ushort)VendorId, null),
        new(0x3302, 0x3BC0),
        new(0x3302, 0x3BC1),
        new(0x3302, 0x3BC2),
        new(0x3302, 0x43E8),
        new(0x3302, 0x43CC),
        new(0x3302, 0x4381),
        new(0x3302, 0xC20F),
        new(0x3302, 0x12C5),
        new(0x3302, 0x20E3),
        new(0x31B2, 0x0111),
        new(0x0A12, 0x4007),
        new(0x0666, 0x0888),
        new(0x31B2, 0xFFF8)
    ];

    public FiioDeviceProfile SelectedProfile { get; set; } = FiioDeviceProfiles.Default;

    public bool IsConnected { get; private set; }

    public string? SelectedDevicePath { get; set; }

    public static IReadOnlyList<HidDeviceCandidate> GetSelectableDevices(IReadOnlyList<HidDeviceCandidate> candidates)
        => candidates.GroupBy(c => c.DevicePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).Where(c =>
            {
                var profile = FiioDeviceProfiles.Match(c.ProductId, c.Product, c.InterfaceNumber);
                return profile is not null && SelectReadbackCandidate(new[] { c }, profile) is not null;
            })
            // A serial device is only identified over HID, so its several HID collections are one device.
            .DistinctBy(c => FiioDeviceProfiles.Match(c.ProductId, c.Product, c.InterfaceNumber) is { } serial && (serial.UsesDspSerial || serial.UsesFiioSerial)
                ? serial.Id
                : c.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private IReadOnlyList<HidDeviceCandidate> RestrictToSelectedDevice(IReadOnlyList<HidDeviceCandidate> candidates)
    {
        if (!string.IsNullOrEmpty(SelectedDevicePath))
        {
            var exact = candidates.Where(c => string.Equals(c.DevicePath, SelectedDevicePath, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (exact.Length > 0) return exact;
            // The saved unit changed its USB ID (e.g. KA15 in the other UAC mode). The same ID on a new path can be a second unit, so that needs a new pick.
            var moved = GetSelectableDevices(candidates)
                .Where(c => DeviceBindingSettings.IsSameUnitInAnotherMode(SelectedDevicePath, c.DevicePath)).ToArray();
            return moved.Length == 1
                ? candidates.Where(c => string.Equals(c.DevicePath, moved[0].DevicePath, StringComparison.OrdinalIgnoreCase)).ToArray()
                : exact;
        }
        var available = GetSelectableDevices(candidates);
        // Ambiguous discovery must never choose a different physical unit by enumeration order.
        return available.Count == 1 ? available : Array.Empty<HidDeviceCandidate>();
    }

    public Task<HidDetectionResult> DetectUsbAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => DetectUsb(cancellationToken), cancellationToken);

    public async Task ConnectUsbAsync(CancellationToken cancellationToken = default)
    {
        var result = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        IsConnected = result.IsDetected;
    }

    public async Task<K13UsbProbeSnapshot> ProbeUsbGetRangeAsync(
        byte startCommand = 0x00,
        byte endCommand = 0x40,
        CancellationToken cancellationToken = default)
    {
        var transportLog = new List<string>
        {
            $"USB HID GET probe started. Commands 0x{startCommand:X2}-0x{endCommand:X2}; no SET/save packets will be sent."
        };

        var profile = SelectedProfile;
        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);

        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No readable FiiO K13 HID interface found. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;

        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        using var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to open K13 HID probe handle.");
        }

        await using var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));

        var responses = new List<K13UsbProbeResponse>();

        for (var command = startCommand; command <= endCommand; command++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[]? response;
            try
            {
                response = await TrySendGetProbeAsync(
                    stream,
                    inputReportLength,
                    outputReportLength,
                    (byte)command,
                    [],
                    transportLog,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                transportLog.Add($"USB GET 0x{command:X2} stopped: {ex.Message}");
                break;
            }

            if (response is not null)
            {
                var dataLength = response.Length > 5 ? response[5] : 0;
                var payload = response.Length > 6
                    ? response[6..Math.Min(response.Length, 6 + dataLength)]
                    : [];
                responses.Add(new K13UsbProbeResponse((byte)command, payload, response));
                transportLog.Add($"USB GET 0x{command:X2} RX: {FormatHex(response)} payload={FormatHex(payload)}");
            }

            await Task.Delay(35, cancellationToken).ConfigureAwait(false);

            if (command == byte.MaxValue)
            {
                break;
            }
        }

        transportLog.Add($"USB HID GET probe complete. Responses: {responses.Count}.");
        return new K13UsbProbeSnapshot(candidate, responses, transportLog);
    }

    public async Task<K13EqReadback> ReadCurrentEqAsync(CancellationToken cancellationToken = default)
    {
        var profile = SelectedProfile;
        if (profile.WalkPlay is not null)
        {
            return await ReadWalkPlayEqAsync(profile, cancellationToken).ConfigureAwait(false);
        }

        if (profile.UsesDspSerial)
        {
            return await ReadDspSerialEqAsync(profile, cancellationToken).ConfigureAwait(false);
        }

        if (profile.KtMicro is not null)
        {
            return await ReadKtMicroEqAsync(profile, cancellationToken).ConfigureAwait(false);
        }

        var transportLog = new List<string>
        {
            $"Readback mode: {profile.DisplayName}, sending GET packets only. No SET/save commands will be sent."
        };

        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);

        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No readable FiiO K13 HID interface found. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;

        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        using var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to open K13 HID readback handle.");
        }

        await using var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));

        var countResponse = await SendGetAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqCount,
            [],
            transportLog,
            cancellationToken).ConfigureAwait(false);

        var bandCount = countResponse.Length > 6 ? countResponse[6] : profile.BandCount;
        bandCount = (byte)Math.Clamp(bandCount, 1, profile.BandCount);

        var presetResponse = await SendGetAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqPreset,
            [],
            transportLog,
            cancellationToken).ConfigureAwait(false);
        var presetId = presetResponse.Length > 6 ? presetResponse[6] : (byte)160;

        var globalGainResponse = await SendGetAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqGlobalGain,
            [],
            transportLog,
            cancellationToken).ConfigureAwait(false);
        var globalGainDb = globalGainResponse.Length > 7
            ? ParseSignedTenths(globalGainResponse[6], globalGainResponse[7])
            : 0.0;
        // The offset was measured on USER presets only.
        if (profile.WritableSlots.Any(slot => slot.Id == presetId))
        {
            globalGainDb = profile.DecodePreampRegister(globalGainDb);
        }

        var eqEnabled = true;
        if (profile.SupportsEqSwitchRead)
        {
            var eqSwitchResponse = await SendGetAsync(
                stream,
                inputReportLength,
                outputReportLength,
                CmdEqSwitch,
                [],
                transportLog,
                cancellationToken).ConfigureAwait(false);
            eqEnabled = eqSwitchResponse.Length > 6 && eqSwitchResponse[6] != 0;
        }

        string? presetName = null;
        if (profile.SupportsUsbPresetNames)
        {
            presetName = await TryReadPresetNameAsync(
                stream,
                inputReportLength,
                outputReportLength,
                presetId,
                transportLog,
                cancellationToken).ConfigureAwait(false);
        }

        var bands = new List<K13EqBandReadback>();
        for (var index = 0; index < bandCount; index++)
        {
            var response = await SendGetAsync(
                stream,
                inputReportLength,
                outputReportLength,
                CmdEqBandItem,
                [(byte)index],
                transportLog,
                cancellationToken).ConfigureAwait(false);

            if (response.Length < 14)
            {
                throw new InvalidOperationException($"Band {index + 1} response was too short: {FormatHex(response)}");
            }

            bands.Add(DecodeBand(response, profile));
        }

        transportLog.Add(
            $"Decoded preset {profile.GetPresetDisplayName(presetId, presetName)}, preamp {globalGainDb:+0.0;-0.0;0.0} dB, EQ enabled={eqEnabled}, bands={bands.Count}.");

        return new K13EqReadback(
            candidate,
            profile,
            presetId,
            presetName,
            globalGainDb,
            eqEnabled,
            bands,
            transportLog);
    }

    public async Task<K13BleDeviceControlsSnapshot> ReadDeviceControlsAsync(
        CancellationToken cancellationToken = default)
    {
        var transportLog = new List<string>
        {
            "USB HID device controls readback started. Candidate FiiO Control setting triplets only."
        };

        var (stream, inputReportLength, outputReportLength, candidate) =
            await OpenSelectedHidAsync("device-controls", transportLog, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var volume = await TryReadUsbSettingByteAsync(stream, inputReportLength, outputReportLength, UsbVolumeCommand, transportLog, cancellationToken)
                .ConfigureAwait(false);
            var volumeLimit = await TryReadUsbSettingByteAsync(stream, inputReportLength, outputReportLength, UsbVolumeLimitCommand, transportLog, cancellationToken)
                .ConfigureAwait(false);
            var gain = await TryReadUsbSettingByteAsync(stream, inputReportLength, outputReportLength, UsbGainModeCommand, transportLog, cancellationToken)
                .ConfigureAwait(false);
            var balance = await TryReadUsbBalanceAsync(stream, inputReportLength, outputReportLength, transportLog, cancellationToken)
                .ConfigureAwait(false);
            var dre = UsbDreCommand is null
                ? null
                : await TryReadUsbSettingByteAsync(stream, inputReportLength, outputReportLength, UsbDreCommand, transportLog, cancellationToken)
                    .ConfigureAwait(false);

            if (UsbDreCommand is null)
            {
                transportLog.Add("USB HID DRE command is not mapped yet; DRE readback skipped.");
            }

            transportLog.Add($"Opened {candidate.InterfaceDisplay} for USB HID device controls.");
            return new K13BleDeviceControlsSnapshot(
                volume is <= 99 ? volume : null,
                volumeLimit is <= 99 ? volumeLimit : null,
                gain,
                balance,
                dre is null ? null : dre != 0,
                transportLog);
        }
    }

    public async Task<K13BleVolumeSnapshot> SetDeviceVolumeAsync(
        byte volume,
        CancellationToken cancellationToken = default)
    {
        if (volume > 99)
        {
            throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 0 and 99.");
        }

        var before = await ReadDeviceControlsAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = await ApplyDeviceControlsAsync(
            volume,
            (byte)(before.VolumeLimit ?? 99),
            before.ChannelBalance ?? 0,
            before.GainMode is not null && before.GainMode != 0,
            before.DreEnabled ?? false,
            cancellationToken).ConfigureAwait(false);
        return new K13BleVolumeSnapshot(
            before.Volume ?? volume,
            snapshot.Volume ?? volume,
            snapshot.Volume == volume,
            "usb device-settings",
            snapshot.TransportLog);
    }

    public async Task<K13BleDeviceControlsSnapshot> ApplyDeviceControlsAsync(
        byte volume,
        byte volumeLimit,
        sbyte channelBalance,
        bool highGain,
        bool dreEnabled,
        CancellationToken cancellationToken = default)
    {
        if (volume > 99)
        {
            throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 0 and 99.");
        }

        if (volumeLimit > 99)
        {
            throw new ArgumentOutOfRangeException(nameof(volumeLimit), "Volume limit must be between 0 and 99.");
        }

        if (channelBalance is < -10 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(channelBalance), "Channel balance must be between L10 and R10.");
        }

        var transportLog = new List<string>
        {
            "USB HID device controls write started. Candidate FiiO Control setting triplets only."
        };

        var (stream, inputReportLength, outputReportLength, _) =
            await OpenSelectedHidAsync("device-control write", transportLog, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await TryWriteUsbSettingAsync(stream, inputReportLength, outputReportLength, UsbVolumeCommand, [volume], transportLog, cancellationToken)
                .ConfigureAwait(false);
            await TryWriteUsbSettingAsync(stream, inputReportLength, outputReportLength, UsbVolumeLimitCommand, [volumeLimit], transportLog, cancellationToken)
                .ConfigureAwait(false);
            await TryWriteUsbSettingAsync(stream, inputReportLength, outputReportLength, UsbGainModeCommand, [highGain ? (byte)1 : (byte)0], transportLog, cancellationToken)
                .ConfigureAwait(false);
            await TryWriteUsbBalanceAsync(stream, inputReportLength, outputReportLength, channelBalance, transportLog, cancellationToken)
                .ConfigureAwait(false);

            if (UsbDreCommand is null)
            {
                transportLog.Add("USB HID DRE command is not mapped yet; DRE write skipped.");
            }
            else
            {
                await TryWriteUsbSettingAsync(stream, inputReportLength, outputReportLength, UsbDreCommand, [dreEnabled ? (byte)1 : (byte)0], transportLog, cancellationToken)
                    .ConfigureAwait(false);
            }

            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        var readback = await ReadDeviceControlsAsync(cancellationToken).ConfigureAwait(false);
        return readback with { TransportLog = transportLog.Concat(readback.TransportLog).ToArray() };
    }

    public Task SavePresetAsync(EqPreset preset, int slot, CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException(
            "Hardware writes are disabled. No SET packets were sent; verify read-only HID detection/readback first.");
    }

    public async Task<K13PresetWriteResult> SaveCurrentUserPresetAsync(
        EqPreset preset,
        byte presetId,
        CancellationToken cancellationToken = default)
    {
        var profile = SelectedProfile;
        if (!profile.WritableSlots.Any(slot => slot.Id == presetId))
        {
            throw new InvalidOperationException($"Device save is limited to writable {profile.DisplayName} USER slots.");
        }

        if (profile.WalkPlay is not null)
        {
            return await SaveWalkPlayPresetAsync(profile, preset, presetId, cancellationToken).ConfigureAwait(false);
        }

        if (profile.UsesDspSerial)
        {
            return await SaveDspSerialPresetAsync(profile, preset, presetId, cancellationToken).ConfigureAwait(false);
        }

        if (profile.KtMicro is not null)
        {
            return await SaveKtMicroPresetAsync(profile, preset, presetId, cancellationToken).ConfigureAwait(false);
        }

        var bands = preset.Bands
            .OrderBy(band => band.Number)
            .Take(profile.BandCount)
            .Select(ToReadbackBand)
            .Select(NormalizeBand)
            .ToArray();
        if (bands.Length == 0)
        {
            throw new InvalidOperationException("Preset has no bands to save.");
        }

        var requestedPreamp = profile.NormalizePreamp(preset.PreampDb);
        var transportLog = new List<string>
        {
            $"Device save mode: writing {bands.Length} band(s) to {profile.GetPresetDisplayName(presetId)}; save command 0x{profile.SaveCommandId:X2} will be sent."
        };

        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);
        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No writable FiiO HID interface found. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;
        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        using var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to open FiiO HID device-save handle.");
        }

        await using var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));
        await RequireSerialReplyAsync(stream, inputReportLength, outputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        await SendSetOnlyAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqPreset,
            [presetId],
            transportLog,
            cancellationToken).ConfigureAwait(false);
        await Task.Delay(profile.SelectSettleMs, cancellationToken).ConfigureAwait(false);

        var activePresetId = await WaitForPresetIdAsync(
            stream,
            inputReportLength,
            outputReportLength,
            presetId,
            transportLog,
            cancellationToken).ConfigureAwait(false);
        if (activePresetId != presetId)
        {
            throw new InvalidOperationException(
                $"Device did not confirm {profile.GetPresetDisplayName(presetId)} before save. Active preset is {profile.GetPresetDisplayName(activePresetId)}.");
        }

        var preampPayload = new byte[2];
        WriteInt16BigEndian(preampPayload, 0, profile.EncodePreampTenths(requestedPreamp));
        await SendSetOnlyAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqGlobalGain,
            preampPayload,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        foreach (var band in bands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SendSetOnlyAsync(
                stream,
                inputReportLength,
                outputReportLength,
                CmdEqBandItem,
                EncodeBand(band, profile),
                transportLog,
                cancellationToken).ConfigureAwait(false);
        }

        await SendSetOnlyAsync(
            stream,
            inputReportLength,
            outputReportLength,
            profile.SaveCommandId,
            [],
            transportLog,
            cancellationToken).ConfigureAwait(false);

        await Task.Delay(profile.SaveSettleMs, cancellationToken).ConfigureAwait(false);
        transportLog.Add($"Saved {preset.Name} to {profile.GetPresetDisplayName(presetId)}.");
        return new K13PresetWriteResult(candidate, profile, presetId, bands.Length, requestedPreamp, transportLog);
    }

    public async Task<K13PresetSelectResult> SelectUserPresetAsync(
        byte presetId,
        CancellationToken cancellationToken = default)
    {
        var profile = SelectedProfile;
        if (!profile.WritableSlots.Any(slot => slot.Id == presetId))
        {
            throw new InvalidOperationException($"Preset select is limited to writable {profile.DisplayName} USER slots.");
        }

        if (profile.WalkPlay is not null)
        {
            return await SelectWalkPlaySlotAsync(profile, presetId, cancellationToken).ConfigureAwait(false);
        }

        if (profile.UsesDspSerial)
        {
            return await SelectDspSerialPresetAsync(profile, presetId, cancellationToken).ConfigureAwait(false);
        }

        if (profile.KtMicro is not null)
        {
            return await SelectKtMicroSlotAsync(profile, presetId, cancellationToken).ConfigureAwait(false);
        }

        var transportLog = new List<string>
        {
            $"Preset select mode: {profile.DisplayName}, one guarded SET packet to command 0x16, USER slots only. No save command will be sent."
        };

        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);

        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No writable FiiO K13 HID interface found. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;

        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        using var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to open K13 HID preset-select handle.");
        }

        await using var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));
        await RequireSerialReplyAsync(stream, inputReportLength, outputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        var beforePresetId = await ReadPresetIdAsync(
            stream,
            inputReportLength,
            outputReportLength,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add(
            $"Current preset before select: {profile.GetPresetDisplayName(beforePresetId)}.");

        await SendSetOnlyAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqPreset,
            [presetId],
            transportLog,
            cancellationToken).ConfigureAwait(false);

        await Task.Delay(850, cancellationToken).ConfigureAwait(false);

        var afterPresetId = await ReadPresetIdAsync(
            stream,
            inputReportLength,
            outputReportLength,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add(
            $"Requested {profile.GetPresetDisplayName(presetId)}. Device readback: {profile.GetPresetDisplayName(afterPresetId)}.");

        return new K13PresetSelectResult(
            candidate,
            profile,
            beforePresetId,
            presetId,
            afterPresetId,
            afterPresetId == presetId,
            transportLog);
    }

    public async Task<K13EqSwitchResult> SetEqEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var transportLog = new List<string>
        {
            $"EQ switch mode: one guarded SET packet to command 0x1A, enabled={enabled}. No save command will be sent."
        };

        var profile = SelectedProfile;
        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);

        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No writable FiiO K13 HID interface found. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;

        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        using var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to open K13 HID EQ-switch handle.");
        }

        await using var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));
        await RequireSerialReplyAsync(stream, inputReportLength, outputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        var before = await ReadEqEnabledAsync(
            stream,
            inputReportLength,
            outputReportLength,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add($"EQ switch before write: {before}.");

        await SendSetOnlyAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqSwitch,
            [enabled ? (byte)1 : (byte)0],
            transportLog,
            cancellationToken).ConfigureAwait(false);

        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        var after = await ReadEqEnabledAsync(
            stream,
            inputReportLength,
            outputReportLength,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add($"Requested EQ enabled={enabled}. Device readback: {after}.");

        return new K13EqSwitchResult(
            candidate,
            before,
            enabled,
            after,
            after == enabled,
            transportLog);
    }

    public async Task<K13GlobalGainWriteResult> SetGlobalGainAsync(
        double gainDb,
        CancellationToken cancellationToken = default)
    {
        var profile = SelectedProfile;
        EnsureFiioProtocol();
        if (!double.IsFinite(gainDb) || gainDb < profile.MinPreampDb || gainDb > profile.MaxGainDb)
        {
            throw new ArgumentOutOfRangeException(nameof(gainDb), $"Global gain must be between {profile.MinPreampDb:F1} and {profile.MaxGainDb:+0.0;-0.0;0.0} dB.");
        }

        // Devices that top out at 0 dB get a higher request lowered, never sent louder.
        var requested = profile.NormalizePreamp(gainDb);
        var transportLog = new List<string>
        {
            $"Global gain mode: {profile.DisplayName}, one guarded SET packet to command 0x17, gain={requested:F1} dB. No save command will be sent."
        };

        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);

        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No writable FiiO K13 HID interface found. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;

        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        using var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to open K13 HID global-gain handle.");
        }

        await using var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));
        await RequireSerialReplyAsync(stream, inputReportLength, outputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        var before = await ReadGlobalGainDbAsync(
            stream,
            inputReportLength,
            outputReportLength,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add($"Global gain before write: {before:F1} dB.");

        var payload = new byte[2];
        WriteInt16BigEndian(payload, 0, profile.EncodePreampTenths(requested));

        await SendSetOnlyAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqGlobalGain,
            payload,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        var after = await ReadGlobalGainDbAsync(
            stream,
            inputReportLength,
            outputReportLength,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add($"Requested global gain {requested:F1} dB. Device readback: {after:F1} dB.");

        return new K13GlobalGainWriteResult(
            candidate,
            before,
            requested,
            after,
            Math.Abs(after - requested) < 0.05,
            transportLog);
    }

    public async Task<K13EqBandWriteResult> SetBandAsync(
        K13EqBandReadback band,
        CancellationToken cancellationToken = default)
    {
        var profile = SelectedProfile;
        if (band.Number < 1 || band.Number > profile.BandCount)
        {
            throw new ArgumentOutOfRangeException(nameof(band), $"Band number must be between 1 and {profile.BandCount}.");
        }

        var requested = NormalizeBand(band);
        var transportLog = new List<string>
        {
            $"Band write mode: {profile.DisplayName}, one guarded SET packet to command 0x15, band={requested.Number}. No save command will be sent."
        };

        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);

        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No writable FiiO K13 HID interface found. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;

        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        using var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to open K13 HID band-write handle.");
        }

        await using var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));
        await RequireSerialReplyAsync(stream, inputReportLength, outputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        var before = await ReadBandAsync(
            stream,
            inputReportLength,
            outputReportLength,
            requested.Number,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add($"Band {requested.Number} before write: {FormatBand(before)}.");

        await SendSetOnlyAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqBandItem,
            EncodeBand(requested, profile),
            transportLog,
            cancellationToken).ConfigureAwait(false);

        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        var after = await ReadBandAsync(
            stream,
            inputReportLength,
            outputReportLength,
            requested.Number,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add($"Requested band {requested.Number}: {FormatBand(requested)}. Device readback: {FormatBand(after)}.");

        return new K13EqBandWriteResult(
            candidate,
            before,
            requested,
            after,
            BandsMatch(requested, after),
            transportLog);
    }

    public async Task<K13PresetNameWriteResult> RenameUserPresetAsync(
        byte presetId,
        string name,
        CancellationToken cancellationToken = default)
    {
        var profile = SelectedProfile;
        if (!profile.SupportsUsbPresetNames)
        {
            throw new InvalidOperationException($"{profile.DisplayName} preset rename is not enabled in WolfEQ yet.");
        }

        if (!profile.WritableSlots.Any(slot => slot.Id == presetId))
        {
            throw new InvalidOperationException($"Preset rename is limited to writable {profile.DisplayName} USER slots.");
        }

        var sanitizedName = SanitizePresetName(name);
        if (string.IsNullOrWhiteSpace(sanitizedName))
        {
            throw new InvalidOperationException("Preset name must contain at least one ASCII letter, number, space, dash, or underscore.");
        }

        var transportLog = new List<string>
        {
            "Preset rename mode: one guarded SET packet to command 0x30, USER slots only."
        };

        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);

        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No writable FiiO K13 HID interface found. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;

        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        using var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to open K13 HID rename handle.");
        }

        await using var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));
        await RequireSerialReplyAsync(stream, inputReportLength, outputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        var data = new byte[1 + sanitizedName.Length];
        data[0] = presetId;
        Encoding.ASCII.GetBytes(sanitizedName, data.AsSpan(1));

        await SendSetOnlyAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdPresetName,
            data,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        await Task.Delay(150, cancellationToken).ConfigureAwait(false);

        var readBackName = await TryReadPresetNameAsync(
            stream,
            inputReportLength,
            outputReportLength,
            presetId,
            transportLog,
            cancellationToken).ConfigureAwait(false);

        transportLog.Add(
            $"Requested USER {presetId - 159} name '{sanitizedName}'. Device readback: '{readBackName ?? "(blank)"}'.");

        return new K13PresetNameWriteResult(
            candidate,
            presetId,
            sanitizedName,
            readBackName,
            transportLog);
    }

    public static byte[] EncodeBand(K13EqBandReadback band, FiioDeviceProfile profile)
    {
        var buffer = new byte[8];
        buffer[0] = (byte)(band.Number - 1);
        WriteInt16BigEndian(buffer, 1, (short)Math.Round(band.GainDb * 10));
        WriteUInt16BigEndian(buffer, 3, (ushort)band.FrequencyHz);
        WriteUInt16BigEndian(buffer, 5, profile.EncodeQRegister((EqFilterType)band.FilterType, band.Q));
        buffer[7] = band.FilterType;
        return buffer;
    }

    public static K13EqBandReadback DecodeBand(byte[] response, FiioDeviceProfile profile)
        => new(
            Number: response[6] + 1,
            FrequencyHz: ParseUInt16BigEndian(response[9], response[10]),
            GainDb: ParseSignedTenths(response[7], response[8]),
            Q: profile.DecodeQRegister((EqFilterType)response[13], ParseHundredths(response[11], response[12])),
            FilterType: response[13]);

    private static K13EqBandReadback ToReadbackBand(EqBand band)
        => new(
            band.Number,
            band.FrequencyHz,
            band.Enabled ? band.GainDb : 0,
            band.Q,
            (byte)band.FilterType);

    private K13EqBandReadback NormalizeBand(K13EqBandReadback band)
    {
        var type = SelectedProfile.SupportsFilter((EqFilterType)band.FilterType)
            ? (EqFilterType)band.FilterType
            : EqFilterType.Peak;
        return band with
        {
            FrequencyHz = Math.Clamp(band.FrequencyHz, 20, 20000),
            GainDb = Math.Clamp(
                Math.Round(double.IsFinite(band.GainDb) ? band.GainDb : 0, 1),
                SelectedProfile.MinGainDb,
                SelectedProfile.MaxGainDb),
            Q = Math.Clamp(
                Math.Round(double.IsFinite(band.Q) ? band.Q : 1, 2),
                SelectedProfile.MinQ,
                SelectedProfile.MaxQFor(type)),
            FilterType = (byte)type
        };
    }

    private bool BandsMatch(K13EqBandReadback requested, K13EqBandReadback actual)
        => requested.Number == actual.Number
           && requested.FrequencyHz == actual.FrequencyHz
           && Math.Abs(requested.GainDb - actual.GainDb) < 0.05
           && SelectedProfile.QMatches((EqFilterType)requested.FilterType, requested.Q, actual.Q)
           && requested.FilterType == actual.FilterType;

    private static string FormatBand(K13EqBandReadback band)
        => $"{band.FilterTypeDisplay} {band.FrequencyHz} Hz {band.GainDb:+0.0;-0.0;0.0} dB Q {band.Q:F2}";

    private HidDetectionResult DetectUsb(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return HidDetectionResult.NotAvailable("Windows HID detection is only available on Windows.");
        }

        HidD_GetHidGuid(out var hidGuid);

        var deviceInfoSet = SetupDiGetClassDevs(
            ref hidGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            DigcfPresent | DigcfDeviceInterface);

        if (deviceInfoSet == InvalidHandleValue)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to enumerate HID devices.");
        }

        var candidates = new List<HidDeviceCandidate>();
        var scannedDeviceCount = 0;

        try
        {
            for (uint index = 0; ; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var interfaceData = new SpDeviceInterfaceData
                {
                    CbSize = Marshal.SizeOf<SpDeviceInterfaceData>()
                };

                if (!SetupDiEnumDeviceInterfaces(
                        deviceInfoSet,
                        IntPtr.Zero,
                        ref hidGuid,
                        index,
                        ref interfaceData))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == ErrorNoMoreItems)
                    {
                        break;
                    }

                    throw new Win32Exception(error, "Unable to enumerate HID device interface.");
                }

                scannedDeviceCount++;

                var devicePath = GetDevicePath(deviceInfoSet, ref interfaceData);

                // Opening an unrelated HID device and reading its strings can block for seconds
                // per request on some hardware (issue #5: ~76 s per operation). When the path
                // already names a USB vendor ID that is not supported, skip it without opening.
                if (ParseHexId(devicePath, "vid") is not null && !PathHasSupportedHidDeviceId(devicePath))
                {
                    continue;
                }

                var device = ReadHidMetadata(devicePath);

                if (IsSupportedHidDevice(device) || PathHasSupportedHidDeviceId(devicePath))
                {
                    candidates.Add(device);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }

        AddSerialOnlyCandidates(candidates);
        var (matchedProfile, matchedCandidate) = MatchProfile(candidates);
        if (matchedProfile is not null)
        {
            SelectedDevicePath ??= matchedCandidate?.DevicePath;
        }

        var result = new HidDetectionResult(scannedDeviceCount, candidates, matchedProfile, matchedCandidate);
        IsConnected = result.IsDetected;
        return result;
    }

    private static string GetDevicePath(IntPtr deviceInfoSet, ref SpDeviceInterfaceData interfaceData)
    {
        SetupDiGetDeviceInterfaceDetail(
            deviceInfoSet,
            ref interfaceData,
            IntPtr.Zero,
            0,
            out var requiredSize,
            IntPtr.Zero);

        var error = Marshal.GetLastWin32Error();
        if (requiredSize == 0 && error != ErrorInsufficientBuffer)
        {
            throw new Win32Exception(error, "Unable to get HID device path length.");
        }

        var detailData = Marshal.AllocHGlobal((int)requiredSize);

        try
        {
            Marshal.WriteInt32(detailData, IntPtr.Size == 8 ? 8 : 6);

            if (!SetupDiGetDeviceInterfaceDetail(
                    deviceInfoSet,
                    ref interfaceData,
                    detailData,
                    requiredSize,
                    out _,
                    IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to get HID device path.");
            }

            return Marshal.PtrToStringUni(IntPtr.Add(detailData, 4)) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(detailData);
        }
    }

    private static HidDeviceCandidate ReadHidMetadata(string devicePath)
    {
        var vendorId = ParseHexId(devicePath, "vid");
        var productId = ParseHexId(devicePath, "pid");
        var interfaceNumber = ParseHexId(devicePath, "mi");
        ushort? versionNumber = null;
        ushort? usagePage = null;
        ushort? usage = null;
        ushort? inputReportLength = null;
        ushort? outputReportLength = null;
        ushort? featureReportLength = null;
        string? manufacturer = null;
        string? product = null;
        string? serialNumber = null;
        string? readbackError = null;

        using var handle = CreateFile(
            devicePath,
            0,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            readbackError = GetWin32ErrorMessage("Unable to open HID metadata handle");
            return new HidDeviceCandidate(
                devicePath,
                vendorId,
                productId,
                versionNumber,
                interfaceNumber,
                manufacturer,
                product,
                serialNumber,
                usagePage,
                usage,
                inputReportLength,
                outputReportLength,
                featureReportLength,
                readbackError);
        }

        var attributes = new HiddAttributes
        {
            Size = Marshal.SizeOf<HiddAttributes>()
        };

        if (HidD_GetAttributes(handle, ref attributes))
        {
            vendorId = attributes.VendorId;
            productId = attributes.ProductId;
            versionNumber = attributes.VersionNumber;
        }
        else
        {
            readbackError = AppendError(readbackError, GetWin32ErrorMessage("Unable to read HID attributes"));
        }

        manufacturer = ReadHidString(handle, HidStringKind.Manufacturer);
        product = ReadHidString(handle, HidStringKind.Product);
        serialNumber = ReadHidString(handle, HidStringKind.SerialNumber);

        if (HidD_GetPreparsedData(handle, out var preparsedData))
        {
            try
            {
                var capsStatus = HidP_GetCaps(preparsedData, out var caps);
                if (capsStatus == HidpStatusSuccess)
                {
                    usagePage = caps.UsagePage;
                    usage = caps.Usage;
                    inputReportLength = caps.InputReportByteLength;
                    outputReportLength = caps.OutputReportByteLength;
                    featureReportLength = caps.FeatureReportByteLength;
                }
                else
                {
                    readbackError = AppendError(readbackError, $"Unable to read HID capabilities: 0x{capsStatus:X8}");
                }
            }
            finally
            {
                HidD_FreePreparsedData(preparsedData);
            }
        }
        else
        {
            readbackError = AppendError(readbackError, GetWin32ErrorMessage("Unable to read HID preparsed data"));
        }

        return new HidDeviceCandidate(
            devicePath,
            vendorId,
            productId,
            versionNumber,
            interfaceNumber,
            manufacturer,
            product,
            serialNumber,
            usagePage,
            usage,
            inputReportLength,
            outputReportLength,
            featureReportLength,
            readbackError);
    }

    private static string? ReadHidString(SafeFileHandle handle, HidStringKind kind)
    {
        var buffer = new byte[256];
        var success = kind switch
        {
            HidStringKind.Manufacturer => HidD_GetManufacturerString(handle, buffer, buffer.Length),
            HidStringKind.Product => HidD_GetProductString(handle, buffer, buffer.Length),
            HidStringKind.SerialNumber => HidD_GetSerialNumberString(handle, buffer, buffer.Length),
            _ => false
        };

        if (!success)
        {
            return null;
        }

        var value = Encoding.Unicode.GetString(buffer);
        var terminatorIndex = value.IndexOf('\0', StringComparison.Ordinal);
        return terminatorIndex >= 0 ? value[..terminatorIndex] : value.TrimEnd('\0');
    }

    private (FiioDeviceProfile? Profile, HidDeviceCandidate? Candidate) MatchProfile(IReadOnlyList<HidDeviceCandidate> candidates)
    {
        candidates = RestrictToSelectedDevice(candidates);
        foreach (var candidate in candidates)
        {
            var profile = FiioDeviceProfiles.Match(
                candidate.ProductId,
                candidate.Product,
                candidate.InterfaceNumber);
            if (profile is null)
            {
                continue;
            }

            var profileCandidate = SelectReadbackCandidate(candidates, profile);
            if (profileCandidate is not null)
            {
                return (profile, profileCandidate);
            }
        }

        var selectedCandidate = SelectReadbackCandidate(candidates, SelectedProfile);
        if (selectedCandidate is not null)
        {
            return (SelectedProfile, selectedCandidate);
        }

        return (null, null);
    }

    /// <summary>
    /// Detection reports whatever is plugged in; it never changes <see cref="SelectedProfile"/>. An operation encodes for the
    /// selected model, so it must stop when another one is connected: the values would be wrong for that device.
    /// </summary>
    internal HidDeviceCandidate? SelectCandidateFor(FiioDeviceProfile profile, HidDetectionResult detection)
    {
        var candidate = SelectReadbackCandidate(RestrictToSelectedDevice(detection.Candidates), profile);
        if (candidate is null && detection.MatchedProfile is { } found && found.Id != profile.Id)
        {
            throw new InvalidOperationException(
                $"{profile.DisplayName} is selected, but {found.DisplayName} is connected. Pick the connected model in Settings, then press Reconnect.");
        }

        return candidate;
    }

    private static HidDeviceCandidate? SelectReadbackCandidate(
        IReadOnlyList<HidDeviceCandidate> candidates,
        FiioDeviceProfile profile)
        => candidates
            .Where(candidate =>
                IsSupportedHidDevice(candidate) &&
                (profile.ProductId is not null
                    ? profile.HasProductId(candidate.ProductId)
                    : FiioDeviceProfiles.ProductNameMatches(profile, candidate.Product)) &&
                (profile.HidInterfaceNumber is null || candidate.InterfaceNumber == profile.HidInterfaceNumber) &&
                (profile.KtMicro is not { } ktMicro || (candidate.VendorId == ktMicro.VendorId && candidate.ProductId == ktMicro.ProductId
                    && candidate is { InputReportLength: KtMicroCodec.ReportSize, OutputReportLength: KtMicroCodec.ReportSize })) &&
                (profile.WalkPlay is null || candidate is { VendorId: 0x3302, InputReportLength: WalkPlayCodec.ReportSize, OutputReportLength: WalkPlayCodec.ReportSize }) &&
                // Serial devices are only identified over HID, never driven by it.
                (profile.UsesDspSerial || profile.UsesFiioSerial || (candidate.InputReportLength > 0 && candidate.OutputReportLength > 0)))
            .OrderByDescending(candidate => profile.HasProductId(candidate.ProductId))
            .ThenByDescending(candidate => FiioDeviceProfiles.ProductNameMatches(profile, candidate.Product))
            .ThenByDescending(candidate => profile.HidInterfaceNumber is not null && candidate.InterfaceNumber == profile.HidInterfaceNumber)
            .ThenByDescending(candidate => candidate.InputReportLength == 33 && candidate.OutputReportLength == 33)
            .ThenByDescending(IsVendorDefinedUsage)
            .ThenByDescending(candidate => candidate.InputReportLength >= 8 && candidate.OutputReportLength >= 8)
            .ThenByDescending(candidate => candidate.OutputReportLength)
            .ThenByDescending(candidate => candidate.UsagePage == 0x0001)
            .FirstOrDefault();

    private static bool IsVendorDefinedUsage(HidDeviceCandidate candidate)
        => candidate.UsagePage is >= 0xFF00;

    private async Task<(Stream Stream, int InputReportLength, int OutputReportLength, HidDeviceCandidate Candidate)> OpenSelectedHidAsync(
        string label,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        var profile = SelectedProfile;
        var detection = await DetectUsbAsync(cancellationToken).ConfigureAwait(false);
        var candidate = SelectCandidateFor(profile, detection);

        if (candidate is null)
        {
            throw new InvalidOperationException(
                $"No writable HID interface found for {label}. Candidates: {detection.Candidates.Count}.");
        }

        var inputReportLength = candidate.InputReportLength ?? 33;
        var outputReportLength = candidate.OutputReportLength ?? 33;
        transportLog.Add(
            $"Opening {candidate.InterfaceDisplay} {candidate.UsageDisplay} with report lengths in/out {inputReportLength}/{outputReportLength}.");

        var handle = CreateFile(
            HandlePath(candidate),
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Unable to open FiiO HID {label} handle.");
        }

        var stream = OpenTransport(handle, Math.Max(inputReportLength, outputReportLength));

        return (stream, inputReportLength, outputReportLength, candidate);
    }

    private async Task<byte?> TryReadUsbSettingByteAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        UsbDeviceSettingCommand command,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await SendGetAsync(
                stream,
                inputReportLength,
                outputReportLength,
                command.Category,
                [command.Command, command.Target],
                transportLog,
                cancellationToken).ConfigureAwait(false);
            var data = ExtractResponsePayload(response);
            var value = ExtractSettingValue(data, command);
            transportLog.Add($"USB HID {command.Name} readback: {(value is null ? "(blank)" : $"0x{value:X2}")}.");
            return value;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or Win32Exception or InvalidOperationException)
        {
            transportLog.Add($"USB HID {command.Name} readback unavailable: {ex.Message}");
            return null;
        }
    }

    private async Task TryWriteUsbSettingAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        UsbDeviceSettingCommand command,
        byte[] payload,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        try
        {
            await SendSetOnlyAsync(
                stream,
                inputReportLength,
                outputReportLength,
                (byte)(command.Category | 0x10),
                [command.Command, command.Target, ..payload],
                transportLog,
                cancellationToken).ConfigureAwait(false);
            transportLog.Add($"USB HID {command.Name} write sent.");
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or Win32Exception or InvalidOperationException)
        {
            transportLog.Add($"USB HID {command.Name} write unavailable: {ex.Message}");
        }
    }

    private async Task<sbyte?> TryReadUsbBalanceAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await SendGetAsync(
                stream,
                inputReportLength,
                outputReportLength,
                UsbChannelBalanceCommand.Category,
                [UsbChannelBalanceCommand.Command, UsbChannelBalanceCommand.Target],
                transportLog,
                cancellationToken).ConfigureAwait(false);
            var data = ExtractResponsePayload(response);
            var balanceData = StripSettingEcho(data, UsbChannelBalanceCommand);
            if (balanceData.Length == 0)
            {
                return null;
            }

            var balance = DecodeChannelBalance(balanceData);
            transportLog.Add($"USB HID channel balance readback: {balance:+0;-0;0}.");
            return balance;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or Win32Exception or InvalidOperationException)
        {
            transportLog.Add($"USB HID channel balance readback unavailable: {ex.Message}");
            return null;
        }
    }

    private async Task TryWriteUsbBalanceAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        sbyte channelBalance,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        var direction = channelBalance < 0 ? (byte)0x01 : channelBalance > 0 ? (byte)0x02 : (byte)0x00;
        var magnitude = (byte)Math.Abs(channelBalance);
        await TryWriteUsbSettingAsync(
            stream,
            inputReportLength,
            outputReportLength,
            UsbChannelBalanceCommand,
            [direction, magnitude],
            transportLog,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> TryReadPresetNameAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        byte presetId,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await SendGetAsync(
                stream,
                inputReportLength,
                outputReportLength,
                CmdPresetName,
                [presetId],
                transportLog,
                cancellationToken).ConfigureAwait(false);

            if (response.Length <= 7)
            {
                return null;
            }

            var dataLength = response[5];
            var start = 7;
            var end = Math.Min(response.Length, start + Math.Min(8, Math.Max(0, dataLength - 1)));
            var nameBytes = response[start..end]
                .TakeWhile(value => value is not 0x00 and not Stop)
                .ToArray();
            var name = Encoding.UTF8.GetString(nameBytes).Trim();
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or Win32Exception or InvalidOperationException)
        {
            transportLog.Add($"Preset name read skipped: {ex.Message}");
            return null;
        }
    }

    private async Task<byte> ReadPresetIdAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        var response = await SendGetAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqPreset,
            [],
            transportLog,
            cancellationToken).ConfigureAwait(false);

        return response.Length > 6 ? response[6] : (byte)160;
    }

    private async Task<byte> WaitForPresetIdAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        byte expectedPresetId,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        byte activePresetId = 0;

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            await Task.Delay(attempt == 1 ? 350 : 250, cancellationToken).ConfigureAwait(false);
            activePresetId = await ReadPresetIdAsync(
                stream,
                inputReportLength,
                outputReportLength,
                transportLog,
                cancellationToken).ConfigureAwait(false);

            if (activePresetId == expectedPresetId)
            {
                if (attempt > 1)
                {
                    transportLog.Add($"Preset confirmation settled after {attempt} reads.");
                }

                return activePresetId;
            }

            transportLog.Add($"Preset confirmation attempt {attempt}: active preset is 0x{activePresetId:X2}, waiting for 0x{expectedPresetId:X2}.");
        }

        return activePresetId;
    }

    private async Task<bool> ReadEqEnabledAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        var response = await SendGetAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqSwitch,
            [],
            transportLog,
            cancellationToken).ConfigureAwait(false);

        return response.Length > 6 && response[6] != 0;
    }

    private async Task<double> ReadGlobalGainDbAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        var response = await SendGetAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqGlobalGain,
            [],
            transportLog,
            cancellationToken).ConfigureAwait(false);

        return response.Length > 7
            ? SelectedProfile.DecodePreampRegister(ParseSignedTenths(response[6], response[7]))
            : 0.0;
    }

    private async Task<K13EqBandReadback> ReadBandAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        int bandNumber,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        var response = await SendGetAsync(
            stream,
            inputReportLength,
            outputReportLength,
            CmdEqBandItem,
            [(byte)(bandNumber - 1)],
            transportLog,
            cancellationToken).ConfigureAwait(false);

        if (response.Length < 14)
        {
            throw new InvalidOperationException($"Band {bandNumber} response was too short: {FormatHex(response)}");
        }

        return DecodeBand(response, SelectedProfile);
    }

    private async Task<byte[]> SendGetAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        byte command,
        byte[] data,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        EnsureFiioProtocol();
        await DrainStaleReportsAsync(stream, inputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        var packet = BuildGetPacket(command, data);
        if (packet.Length + 1 > outputReportLength)
        {
            throw new InvalidOperationException(
                $"GET 0x{command:X2} packet length {packet.Length} does not fit HID output report length {outputReportLength}.");
        }

        var outputReport = new byte[outputReportLength];
        outputReport[0] = SelectedProfile.ReportId;
        packet.CopyTo(outputReport.AsSpan(1));

        transportLog.Add($"GET 0x{command:X2} TX: {FormatHex(packet)}");
        await stream.WriteAsync(outputReport, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var rawReport = await ReadReportWithTimeoutAsync(
                stream,
                inputReportLength,
                TimeSpan.FromSeconds(2),
                cancellationToken).ConfigureAwait(false);

            if (rawReport is null)
            {
                transportLog.Add($"GET 0x{command:X2} RX timeout on attempt {attempt}.");
                continue;
            }

            var response = StripReportId(rawReport);
            transportLog.Add($"GET 0x{command:X2} RX: {FormatHex(response)}");

            // A band reply names its band, so a late reply for another band is never taken for this one.
            if (response.Length > 4 && response[0] == GetHead && response[4] == command
                && (command != CmdEqBandItem || data.Length == 0 || response.Length <= 6 || response[6] == data[0]))
            {
                return response;
            }

            transportLog.Add(
                $"GET 0x{command:X2} ignored non-matching response on attempt {attempt}: {FormatHex(response)}");
        }

        throw new TimeoutException($"No matching response for GET 0x{command:X2}.");
    }

    private async Task<byte[]?> TrySendGetProbeAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        byte command,
        byte[] data,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        EnsureFiioProtocol();
        await DrainStaleReportsAsync(stream, inputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        var packet = BuildGetPacket(command, data);
        if (packet.Length + 1 > outputReportLength)
        {
            transportLog.Add($"GET 0x{command:X2} skipped: packet too long for HID output report.");
            return null;
        }

        var outputReport = new byte[outputReportLength];
        outputReport[0] = SelectedProfile.ReportId;
        packet.CopyTo(outputReport.AsSpan(1));

        await stream.WriteAsync(outputReport, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        var rawReport = await ReadReportWithTimeoutAsync(
            stream,
            inputReportLength,
            TimeSpan.FromMilliseconds(350),
            cancellationToken).ConfigureAwait(false);

        if (rawReport is null)
        {
            return null;
        }

        var response = StripReportId(rawReport);
        return response.Length > 4 && response[0] == GetHead && response[4] == command
            ? response
            : null;
    }

    private async Task SendSetOnlyAsync(
        Stream stream,
        int inputReportLength,
        int outputReportLength,
        byte command,
        byte[] data,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        EnsureFiioProtocol();
        await DrainStaleReportsAsync(stream, inputReportLength, transportLog, cancellationToken).ConfigureAwait(false);

        var packet = BuildSetPacket(command, data);
        if (packet.Length + 1 > outputReportLength)
        {
            throw new InvalidOperationException(
                $"SET 0x{command:X2} packet length {packet.Length} does not fit HID output report length {outputReportLength}.");
        }

        var outputReport = new byte[outputReportLength];
        outputReport[0] = SelectedProfile.ReportId;
        packet.CopyTo(outputReport.AsSpan(1));

        transportLog.Add($"SET 0x{command:X2} TX: {FormatHex(packet)}");
        await stream.WriteAsync(outputReport, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task DrainStaleReportsAsync(
        Stream stream,
        int inputReportLength,
        List<string> transportLog,
        CancellationToken cancellationToken)
    {
        var drained = 0;
        const int maximumReportsToDrain = 32;
        while (drained < maximumReportsToDrain)
        {
            var rawReport = await ReadReportWithTimeoutAsync(
                stream,
                inputReportLength,
                TimeSpan.FromMilliseconds(40),
                cancellationToken).ConfigureAwait(false);

            if (rawReport is null)
            {
                break;
            }

            drained++;
        }

        if (drained > 0)
        {
            transportLog.Add($"Drained {drained} stale HID report(s).");
        }

        if (drained == maximumReportsToDrain)
        {
            transportLog.Add("Stopped draining stale HID reports at the safety limit.");
        }
    }

    private static async Task<byte[]?> ReadReportWithTimeoutAsync(
        Stream stream,
        int inputReportLength,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[inputReportLength];

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            var length = await stream.ReadAsync(buffer, timeoutCts.Token).ConfigureAwait(false);
            return length > 0 ? buffer[..length] : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private byte[] StripReportId(byte[] report)
        => report.Length > 0 && report[0] == SelectedProfile.ReportId ? report[1..] : report;

    private static byte[] ExtractResponsePayload(byte[] response)
    {
        if (response.Length <= 6)
        {
            return [];
        }

        var dataLength = response[5];
        return response[6..Math.Min(response.Length, 6 + dataLength)];
    }

    private static byte[] StripSettingEcho(byte[] data, UsbDeviceSettingCommand command)
        => data.Length >= 2 && data[0] == command.Command && data[1] == command.Target
            ? data[2..]
            : data;

    private static byte? ExtractSettingValue(byte[] data, UsbDeviceSettingCommand command)
    {
        var payload = StripSettingEcho(data, command);
        return payload.Length == 0 ? null : payload[^1];
    }

    private static sbyte DecodeChannelBalance(byte[] data)
    {
        if (data.Length >= 2)
        {
            return data[0] switch
            {
                0x01 => (sbyte)-Math.Min(data[1], (byte)10),
                0x02 => (sbyte)Math.Min(data[1], (byte)10),
                _ => 0
            };
        }

        return unchecked((sbyte)data[0]);
    }

    /// <summary>KA15 only: switches the USB audio class (1 = UAC 1.0, 2 = UAC 2.0) with one guarded SET to command 0x20. The device re-enumerates under a new USB ID.</summary>
    public async Task<string> SetKa15UacModeAsync(int uacMode, CancellationToken cancellationToken = default)
    {
        if (uacMode is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(uacMode), "UAC mode must be 1 or 2.");
        }

        var profile = SelectedProfile;
        if (profile.Id != FiioDeviceProfiles.Ka15.Id)
        {
            throw new InvalidOperationException("The UAC mode switch is only available for the FiiO KA15.");
        }

        var transportLog = new List<string>
        {
            $"UAC mode switch: one SET packet to command 0x20 (UAC {uacMode}.0). Nothing else is written."
        };
        var (stream, inputReportLength, outputReportLength, _) =
            await OpenSelectedHidAsync("UAC mode switch", transportLog, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await SendSetOnlyAsync(
                stream,
                inputReportLength,
                outputReportLength,
                CmdUacMode,
                [(byte)(uacMode == 2 ? 0x01 : 0x00)],
                transportLog,
                cancellationToken).ConfigureAwait(false);
        }

        return $"KA15 switched to UAC {uacMode}.0. It reconnects to Windows under a new USB ID in a few seconds.";
    }

    private static byte[] BuildGetPacket(byte command, byte[] data)
    {
        if (data.Length > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(data), "HID command payloads cannot exceed 255 bytes.");
        }

        var packet = new byte[8 + data.Length];
        packet[0] = GetHead;
        packet[1] = GetStart;
        packet[4] = command;
        packet[5] = (byte)data.Length;
        data.CopyTo(packet.AsSpan(6));
        packet[^2] = 0x00;
        packet[^1] = Stop;
        return packet;
    }

    private static byte[] BuildSetPacket(byte command, byte[] data)
    {
        if (data.Length > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(data), "HID command payloads cannot exceed 255 bytes.");
        }

        var packet = new byte[8 + data.Length];
        packet[0] = SetHead;
        packet[1] = SetStart;
        packet[4] = command;
        packet[5] = (byte)data.Length;
        data.CopyTo(packet.AsSpan(6));
        packet[^2] = 0x00;
        packet[^1] = Stop;
        return packet;
    }

    private static string SanitizePresetName(string name)
    {
        var sanitized = new string(name
            .Trim()
            .Where(character => character is >= ' ' and <= '~')
            .Take(8)
            .ToArray());

        return sanitized;
    }

    private static string FormatHex(IReadOnlyList<byte> bytes)
        => string.Join(" ", bytes.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));

    private static double ParseSignedTenths(byte high, byte low)
        => (short)((high << 8) | low) / 10.0;

    private static double ParseHundredths(byte high, byte low)
        => ParseUInt16BigEndian(high, low) / 100.0;

    private static int ParseUInt16BigEndian(byte high, byte low)
        => (high << 8) | low;

    private static ushort? ParseHexId(string devicePath, string key)
    {
        var marker = $"{key}_";
        var markerIndex = devicePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return null;
        }

        var start = markerIndex + marker.Length;
        var end = start;

        while (end < devicePath.Length && Uri.IsHexDigit(devicePath[end]))
        {
            end++;
        }

        if (end == start)
        {
            return null;
        }

        return ushort.TryParse(
            devicePath[start..end],
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out var value)
            ? value
            : null;
    }

    private static bool IsSupportedHidDevice(HidDeviceCandidate candidate)
        => candidate.VendorId is ushort vendorId
           && SupportedHidDeviceIds.Any(id =>
               id.VendorId == vendorId
               && (id.ProductId is null || candidate.ProductId == id.ProductId));

    private static bool PathHasSupportedHidDeviceId(string devicePath)
        => SupportedHidDeviceIds.Any(id =>
            devicePath.Contains($"vid_{id.VendorId:X4}", StringComparison.OrdinalIgnoreCase)
            && (id.ProductId is null || devicePath.Contains($"pid_{id.ProductId.Value:X4}", StringComparison.OrdinalIgnoreCase)));

    private static string GetWin32ErrorMessage(string prefix)
    {
        var error = Marshal.GetLastWin32Error();
        return $"{prefix}: {new Win32Exception(error).Message} (0x{error:X8})";
    }

    private static string? AppendError(string? existing, string next)
        => string.IsNullOrWhiteSpace(existing) ? next : $"{existing}; {next}";

    private static void WriteUInt16BigEndian(byte[] buffer, int offset, ushort value)
    {
        buffer[offset] = (byte)(value >> 8);
        buffer[offset + 1] = (byte)(value & 0xFF);
    }

    private static void WriteInt16BigEndian(byte[] buffer, int offset, short value)
    {
        buffer[offset] = (byte)((value >> 8) & 0xFF);
        buffer[offset + 1] = (byte)(value & 0xFF);
    }

    private enum HidStringKind
    {
        Manufacturer,
        Product,
        SerialNumber
    }

    private const int DigcfPresent = 0x00000002;
    private const int DigcfDeviceInterface = 0x00000010;
    private const int ErrorNoMoreItems = 259;
    private const int ErrorInsufficientBuffer = 122;
    private const int HidpStatusSuccess = 0x00110000;
    private const byte GetHead = 0xBB;
    private const byte GetStart = 0x0B;
    private const byte SetHead = 0xAA;
    private const byte SetStart = 0x0A;
    private const byte Stop = 0xEE;
    private const byte CmdEqBandItem = 0x15;
    private const byte CmdEqPreset = 0x16;
    private const byte CmdUacMode = 0x20;
    private const byte CmdEqGlobalGain = 0x17;
    private const byte CmdEqCount = 0x18;
    private const byte CmdEqSwitch = 0x1A;
    private const byte CmdPresetName = 0x30;
    private static readonly UsbDeviceSettingCommand UsbVolumeCommand = new("volume", 0x02, 0x01, 0x01);
    private static readonly UsbDeviceSettingCommand UsbGainModeCommand = new("gain mode", 0x02, 0x02, 0x01);
    private static readonly UsbDeviceSettingCommand UsbVolumeLimitCommand = new("volume limit", 0x02, 0x03, 0x01);
    private static readonly UsbDeviceSettingCommand UsbChannelBalanceCommand = new("channel balance", 0x02, 0x06, 0x01);
    private static readonly UsbDeviceSettingCommand? UsbDreCommand = null;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint FileFlagOverlapped = 0x40000000;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        IntPtr enumerator,
        IntPtr hwndParent,
        int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HiddAttributes attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetManufacturerString(SafeFileHandle hidDeviceObject, byte[] buffer, int bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, byte[] buffer, int bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetSerialNumberString(SafeFileHandle hidDeviceObject, byte[] buffer, int bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int CbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HiddAttributes
    {
        public int Size;
        public ushort VendorId;
        public ushort ProductId;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;

        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }
}

internal sealed record HidDeviceId(ushort VendorId, ushort? ProductId);

internal sealed record UsbDeviceSettingCommand(string Name, byte Category, byte Command, byte Target);

public sealed record HidDetectionResult(
    int ScannedDeviceCount,
    IReadOnlyList<HidDeviceCandidate> Candidates,
    FiioDeviceProfile? MatchedProfile = null,
    HidDeviceCandidate? MatchedCandidate = null,
    string? ScanError = null)
{
    public bool IsDetected => ScanError is null && MatchedCandidate is not null;
    public bool HasExpectedInterface => Candidates.Any(candidate => candidate.InterfaceNumber == FiioK13DeviceService.ExpectedHidInterface);

    public string StatusMessage
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ScanError))
            {
                return ScanError;
            }

            if (Candidates.Count == 0)
            {
                return $"No supported device found. Scanned {ScannedDeviceCount} HID interface(s).";
            }

            if (MatchedProfile is not null && MatchedCandidate is not null)
            {
                return $"Detected {MatchedProfile.DisplayLabel} on {MatchedCandidate.InterfaceDisplay}.";
            }

            return "A supported device was found. Choose its model in Settings.";
        }
    }

    public static HidDetectionResult NotAvailable(string message)
        => new(0, [], null, null, message);
}

public sealed record HidDeviceCandidate(
    string DevicePath,
    ushort? VendorId,
    ushort? ProductId,
    ushort? VersionNumber,
    ushort? InterfaceNumber,
    string? Manufacturer,
    string? Product,
    string? SerialNumber,
    ushort? UsagePage,
    ushort? Usage,
    ushort? InputReportLength,
    ushort? OutputReportLength,
    ushort? FeatureReportLength,
    string? ReadbackError)
{
    public string DisplayName
        => !string.IsNullOrWhiteSpace(Product)
            ? Product
            : !string.IsNullOrWhiteSpace(Manufacturer)
                ? Manufacturer
                : "Unknown HID device";

    public string VendorProductDisplay
        => $"{FormatHex(VendorId)}:{FormatHex(ProductId)}";

    public string InterfaceDisplay
        => InterfaceNumber is ushort interfaceNumber ? $"MI_{interfaceNumber:X2}" : "MI_??";

    public string UsageDisplay
        => UsagePage is ushort usagePage && Usage is ushort usage
            ? $"usage 0x{usagePage:X4}/0x{usage:X4}"
            : "usage unknown";

    public string ReportLengthDisplay
        => $"reports in/out/feature {InputReportLength?.ToString(CultureInfo.InvariantCulture) ?? "?"}/" +
           $"{OutputReportLength?.ToString(CultureInfo.InvariantCulture) ?? "?"}/" +
           $"{FeatureReportLength?.ToString(CultureInfo.InvariantCulture) ?? "?"}";

    public bool IsExpectedInterface
        => InterfaceNumber == FiioK13DeviceService.ExpectedHidInterface;

    public static HidDeviceCandidate Error(string message)
        => new(string.Empty, null, null, null, null, null, null, null, null, null, null, null, null, message);

    private static string FormatHex(ushort? value)
        => value is ushort number ? $"0x{number:X4}" : "0x????";
}

public sealed record K13EqReadback(
    HidDeviceCandidate Candidate,
    FiioDeviceProfile Profile,
    byte PresetId,
    string? PresetName,
    double GlobalGainDb,
    bool EqEnabled,
    IReadOnlyList<K13EqBandReadback> Bands,
    IReadOnlyList<string> TransportLog)
{
    public string PresetDisplayName => Profile.GetPresetDisplayName(PresetId, PresetName);

    public static string GetPresetDisplayName(byte presetId, string? presetName = null)
        => FiioDeviceProfiles.Default.GetPresetDisplayName(presetId, presetName);
}

public sealed record K13EqBandReadback(
    int Number,
    int FrequencyHz,
    double GainDb,
    double Q,
    byte FilterType)
{
    public string FilterTypeDisplay => FilterType switch
    {
        0 => "Peak",
        1 => "LowShelf",
        2 => "HighShelf",
        3 => "BandPass",
        4 => "LowPass",
        5 => "HighPass",
        6 => "AllPass",
        _ => $"Unknown({FilterType})"
    };
}

public sealed record K13PresetNameWriteResult(
    HidDeviceCandidate Candidate,
    byte PresetId,
    string RequestedName,
    string? ReadBackName,
    IReadOnlyList<string> TransportLog)
{
    public string UserSlotDisplay => $"USER {PresetId - 159}";
}

public sealed record K13PresetSelectResult(
    HidDeviceCandidate Candidate,
    FiioDeviceProfile Profile,
    byte BeforePresetId,
    byte RequestedPresetId,
    byte AfterPresetId,
    bool Confirmed,
    IReadOnlyList<string> TransportLog)
{
    public string BeforeDisplay => Profile.GetPresetDisplayName(BeforePresetId);
    public string RequestedDisplay => Profile.GetPresetDisplayName(RequestedPresetId);
    public string AfterDisplay => Profile.GetPresetDisplayName(AfterPresetId);
}

public sealed record K13PresetWriteResult(
    HidDeviceCandidate Candidate,
    FiioDeviceProfile Profile,
    byte PresetId,
    int BandCount,
    double PreampDb,
    IReadOnlyList<string> TransportLog)
{
    public string PresetDisplay => Profile.GetPresetDisplayName(PresetId);
}

public sealed record K13GlobalGainWriteResult(
    HidDeviceCandidate Candidate,
    double BeforeGainDb,
    double RequestedGainDb,
    double AfterGainDb,
    bool Confirmed,
    IReadOnlyList<string> TransportLog);

public sealed record K13EqBandWriteResult(
    HidDeviceCandidate Candidate,
    K13EqBandReadback BeforeBand,
    K13EqBandReadback RequestedBand,
    K13EqBandReadback AfterBand,
    bool Confirmed,
    IReadOnlyList<string> TransportLog);

public sealed record K13UsbProbeSnapshot(
    HidDeviceCandidate Candidate,
    IReadOnlyList<K13UsbProbeResponse> Responses,
    IReadOnlyList<string> TransportLog);

public sealed record K13UsbProbeResponse(
    byte Command,
    IReadOnlyList<byte> Payload,
    IReadOnlyList<byte> RawResponse)
{
    public string PayloadHex => string.Join(" ", Payload.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
    public string RawHex => string.Join(" ", RawResponse.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
}

public sealed record K13EqSwitchResult(
    HidDeviceCandidate Candidate,
    bool BeforeEnabled,
    bool RequestedEnabled,
    bool AfterEnabled,
    bool Confirmed,
    IReadOnlyList<string> TransportLog);
