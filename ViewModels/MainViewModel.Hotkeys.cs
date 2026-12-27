using WolfEQ.Models;
using WolfEQ.Services;
using WolfEQ.Services.SystemEq;

namespace WolfEQ.ViewModels;

/// <summary>
/// What the global keyboard shortcuts do. The user may be in a game, so a shortcut never opens a
/// dialog: when something is in the way it does nothing and leaves the reason in the status text.
/// </summary>
public sealed partial class MainViewModel
{
    private HotkeysViewModel? _hotkeys;
    private Func<string?>? _hotkeyBlockReason;
    private int _hotkeyReadyTick = Environment.TickCount;

    public HotkeysViewModel Hotkeys => _hotkeys ??= new HotkeysViewModel(RunHotkey);

    /// <summary>Test hook: replaces the real slot switch.</summary>
    internal Action<DeviceUserPresetOption>? HotkeySlotSwitchOverride { get; set; }

    /// <param name="blockReason">Why shortcuts must not act right now (starting up, a dialog is open), or null.</param>
    public void StartHotkeys(IHotkeyRegistrar registrar, Func<string?>? blockReason = null, HotkeySettings? settings = null)
    {
        _hotkeyBlockReason = blockReason;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IntegrationControlsEnabled) && IntegrationControlsEnabled)
                _hotkeyReadyTick = Environment.TickCount;
        };
        Hotkeys.Start(registrar, settings);
    }

    internal void RunHotkey(HotkeyAction action, int pressedTick)
    {
        // Presses made during a device operation can arrive after it; drop them instead of switching again.
        // The upper bound keeps the tick counter's wrap-around from blocking later presses.
        if (unchecked(_hotkeyReadyTick - pressedTick) is > 0 and < 60_000) return;
        if (_hotkeyBlockReason?.Invoke() is { } reason) { SkipHotkey(reason); return; }
        if (!IntegrationControlsEnabled)
        {
            // A device operation already shows its own progress in the status text.
            if (!IsDeviceBusy) SkipHotkey("WolfEQ is busy. Try again in a moment.");
            return;
        }

        switch (action)
        {
            case HotkeyAction.Next: StepSlotOrPreset(1); break;
            case HotkeyAction.Previous: StepSlotOrPreset(-1); break;
            case HotkeyAction.ToggleSoftwareEq: ToggleSoftwareEqFromHotkey(); break;
            case HotkeyAction.SwitchCompare:
                if (HasComparePreset) SwapCompareCommand.Execute(null);
                else SkipHotkey("There is no saved EQ to compare with.");
                break;
        }
    }

    private void StepSlotOrPreset(int step)
    {
        if (EditorSession.WouldReplaceUnsavedEdits)
        {
            SkipHotkey("You have unsaved changes. Save them first.");
            return;
        }
        if (IsSystemEqSelected) StepPreset(step);
        else StepSlot(step);
    }

    private void StepSlot(int step)
    {
        if (!IsDeviceConnected) { SkipHotkey("No device is connected."); return; }
        var slots = DeviceUserPresets.Where(slot => SelectedDeviceProfile.WritableSlots.Any(writable => writable.Id == slot.PresetId)).ToList();
        if (slots.Count < 2) { SkipHotkey("This device has no other USER slot."); return; }
        var current = TrayConfirmedPresetId ?? SelectedDeviceUserPreset.PresetId;
        var target = slots[NextIndex(slots.FindIndex(slot => slot.PresetId == current), step, slots.Count)];
        if (HotkeySlotSwitchOverride is { } replacement) replacement(target);
        else if (SwitchSlotCommand.CanExecute(target)) SwitchSlotCommand.Execute(target);
    }

    private void StepPreset(int step)
    {
        if (!IsSoftwareEqReadyForHotkey()) return;
        // Same order as the tray menu, without its limit.
        var presets = SelectTrayQuickPresets(Presets, int.MaxValue).ToList();
        var current = SelectedPreset is { } selected ? presets.IndexOf(selected) : -1;
        var next = presets.Count == 0 ? null : presets[NextIndex(current, step, presets.Count)];
        if (next is null || ReferenceEquals(next, SelectedPreset)) { SkipHotkey("There is no other preset in your library."); return; }
        if (TryOpenTrayQuickPreset(next) && SystemEqBypassed)
            Status = $"Opened '{next.Name}'. Software EQ is off, so you won't hear it yet.";
    }

    private void ToggleSoftwareEqFromHotkey()
    {
        if (!IsSystemEqSelected) { SkipHotkey("This shortcut only works in Software EQ mode."); return; }
        if (!IsSoftwareEqReadyForHotkey()) return;
        SystemEqBypassed = !SystemEqBypassed;
        Status = SystemEqBypassed ? "Software EQ off." : "Software EQ on.";
        AddLog(Status);
    }

    private bool IsSoftwareEqReadyForHotkey()
    {
        if (SystemEqState is not (SystemEqState.NeedsInstall or SystemEqState.NeedsDeviceSelection or SystemEqState.Blocked)) return true;
        SkipHotkey("Software EQ is not set up yet.");
        return false;
    }

    /// <summary>Wraps around; from outside the list, next is the first item and previous the last.</summary>
    private static int NextIndex(int current, int step, int count)
        => current < 0 ? (step > 0 ? 0 : count - 1) : (current + step + count) % count;

    private void SkipHotkey(string reason)
    {
        Status = $"Shortcut skipped. {reason}";
        AddLog(Status);
    }
}
