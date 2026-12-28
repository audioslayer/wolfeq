using System.IO;
using System.Text.Json;
using WolfEQ.Models;

namespace WolfEQ.ViewModels;

/// <summary>
/// Which headphone a slot's EQ is for. A device keeps only the bands, so this is remembered on this PC next to the
/// slot name, and the target line and name are still there after a restart.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The slot the detached editor content was read from.</summary>
    private byte? _editorSlotId;

    /// <summary>The name you gave the slot the open EQ was read from, or null if it has none.</summary>
    private string? EditorSlotEqName
        => _editorSlotId is byte id && DeviceUserPresets.FirstOrDefault(option => option.PresetId == id)?.LocalEqName is { } name
           && !string.IsNullOrWhiteSpace(name) ? name : null;

    private void RememberSlotContent(string? devicePath, string profileId, byte slotId, string? name, string? measurementPath)
    {
        if (name is not null) RememberSlotName(devicePath, profileId, slotId, name);
        RememberSlotMeasurement(devicePath, profileId, slotId, measurementPath);
    }

    private void RememberSlotMeasurement(string? devicePath, string profileId, byte slotId, string? measurementPath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return;
        try { _slotNames.SaveMeasurement(devicePath, profileId, slotId, measurementPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            AddLog($"The slot's headphone could not be saved: {ex.Message}");
        }
    }

    /// <summary>
    /// The name to keep for editor content written to a slot. EQ read from a slot has no preset name of its own,
    /// so it keeps that slot's name instead of becoming "From USER 1". Null leaves the slot's name alone.
    /// </summary>
    private string? NameForWrittenEditor(EqPreset preset, byte targetSlotId)
    {
        if (SelectedPreset is not null) return preset.Name;
        return EditorSlotEqName is { } name ? name : targetSlotId == _editorSlotId ? null : preset.Name;
    }

    /// <summary>Call once a slot's EQ fills the editor. Finds its headphone unless the open one still applies.</summary>
    private void RestoreSlotTarget(byte slotId, string profileId)
    {
        _editorSlotId = slotId;
        if (_targetCurvePath is not null) return;

        string? path = null;
        try { path = _slotNames.LoadMeasurements(_binding.UsbPath, profileId).GetValueOrDefault(slotId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            AddLog($"Could not load the slot's headphone: {ex.Message}");
        }

        // Otherwise its name may be a headphone: the AutoEq preset name, or one you typed. It is looked up when you turn Target on.
        var name = DeviceUserPresets.FirstOrDefault(option => option.PresetId == slotId)?.LocalEqName;
        if (path is not null || string.IsNullOrWhiteSpace(name) || name.StartsWith("From ", StringComparison.Ordinal)) name = null;
        _targetCurveBands = Bands;
        SetTargetCurvePath(path, name);
    }
}
