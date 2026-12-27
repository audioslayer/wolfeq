using System.IO;
using System.Text.Json;
using WolfEQ.Services;

namespace WolfEQ.ViewModels;

public sealed partial class MainViewModel
{
    private readonly DeviceSlotNameService _slotNames = new();

    private void RefreshLocalSlotNames()
    {
        if (DeviceUserPresets is null || SelectedDeviceProfile is null) return;
        Dictionary<byte, string> names;
        try { names = _slotNames.Load(_binding.UsbPath, SelectedDeviceProfile.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            AddLog($"Could not load local slot names: {ex.Message}");
            names = [];
        }
        for (var index = 0; index < DeviceUserPresets.Count; index++)
        {
            var previous = DeviceUserPresets[index];
            names.TryGetValue(previous.PresetId, out var name);
            var updated = previous with { LocalEqName = name };
            if (updated == previous) continue;
            DeviceUserPresets[index] = updated;
            if (_selectedDeviceUserPreset?.PresetId == updated.PresetId)
            {
                _selectedDeviceUserPreset = updated;
                OnPropertyChanged(nameof(SelectedDeviceUserPreset));
            }
        }
    }

    public const int MaxSlotNameLength = 40;

    /// <summary>Asks for a slot name and saves it on this PC. Nothing is sent to the device. False when nothing changed.</summary>
    internal bool PromptRenameSlot(DeviceUserPresetOption slot)
    {
        if (TextPromptDialog is not { } prompt) return false;
        if (string.IsNullOrWhiteSpace(_binding.UsbPath))
        {
            Status = "Save your USB device in Settings first, then you can name its slots.";
            return false;
        }

        var name = prompt(new TextPromptRequest(
            $"Name {slot.SlotLabel}",
            "Only WolfEQ shows this name. Writing another preset to this slot replaces it with that preset's name.",
            slot.LocalEqName ?? string.Empty,
            "Save",
            ValidateSlotName))?.Trim();
        if (name is null || ValidateSlotName(name) is not null) return false;
        RememberSlotName(_binding.UsbPath, SelectedDeviceProfile.Id, slot.PresetId, name);
        if (_editorSlotId == slot.PresetId) RestoreSlotTarget(slot.PresetId, SelectedDeviceProfile.Id);
        Status = $"{slot.SlotLabel} is now called {name}.";
        AddLog(Status);
        return true;
    }

    private static string? ValidateSlotName(string name) => name.Trim() switch
    {
        "" => "Enter a name.",
        { Length: > MaxSlotNameLength } => $"Use {MaxSlotNameLength} characters or fewer.",
        var text when text.Any(char.IsControl) => "Names can't contain control characters.",
        _ => null
    };

    private void RememberSlotName(string? devicePath, string profileId, byte slotId, string name)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return;
        try { _slotNames.Save(devicePath, profileId, slotId, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            AddLog($"The local slot name could not be saved: {ex.Message}");
        }
        RefreshLocalSlotNames();
    }
}
