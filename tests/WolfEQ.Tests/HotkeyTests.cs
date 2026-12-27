using System.IO;
using System.Reflection;
using System.Windows.Input;
using WolfEQ.Models;
using WolfEQ.Services;
using WolfEQ.ViewModels;
using Xunit;

namespace WolfEQ.Tests;

public sealed class HotkeyTests : IDisposable
{
    private const ModifierKeys CtrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
    private static readonly HotkeyGesture Right = new(CtrlAlt, Key.Right);
    private static readonly HotkeyGesture Left = new(CtrlAlt, Key.Left);
    private readonly SystemEqTestRig _rig = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wolfeq-hotkeys-{Guid.NewGuid():N}.json");
    private readonly FakeHotkeyRegistrar _keys = new();

    [Fact]
    public void KeysHaveReadableNamesAndSurviveSaving()
    {
        Assert.Equal("Ctrl + Alt + Right", Right.ToString());
        Assert.Equal("Ctrl + Alt + Shift + Win + Page Down", new HotkeyGesture(
            CtrlAlt | ModifierKeys.Shift | ModifierKeys.Windows, Key.PageDown).ToString());
        Assert.Equal("Alt + 5", new HotkeyGesture(ModifierKeys.Alt, Key.D5).ToString());
        Assert.Equal("Win + Num 5", new HotkeyGesture(ModifierKeys.Windows, Key.NumPad5).ToString());
        foreach (var key in new[] { Key.PageDown, Key.OemPlus, Key.D5, Key.F13, Key.MediaNextTrack })
        {
            var gesture = new HotkeyGesture(CtrlAlt, key);
            Assert.True(HotkeyGesture.TryParse(gesture.Serialize(), out var parsed));
            Assert.Equal(gesture, parsed);
        }
    }

    [Theory]
    [InlineData(ModifierKeys.None, Key.K, false)]
    [InlineData(ModifierKeys.Shift, Key.K, false)]
    [InlineData(ModifierKeys.None, Key.F12, false)]
    [InlineData(ModifierKeys.None, Key.F13, true)]
    [InlineData(ModifierKeys.None, Key.F24, true)]
    [InlineData(ModifierKeys.Windows, Key.K, true)]
    [InlineData(ModifierKeys.Control, Key.LeftCtrl, false)]
    [InlineData(ModifierKeys.Control, Key.Escape, false)]
    public void OnlySafeKeysAreValid(ModifierKeys modifiers, Key key, bool valid)
        => Assert.Equal(valid, new HotkeyGesture(modifiers, key).IsValid);

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"Next\":null,\"Previous\":\"K\",\"ToggleSoftwareEq\":\"Ctrl+9999\",\"Other\":\"Ctrl+K\"}")]
    public void DamagedSettingsGiveNoShortcuts(string text)
    {
        File.WriteAllText(_path, text);
        Assert.Empty(HotkeySettings.Load(_path).Gestures);
    }

    [Fact]
    public void NothingIsAssignedByDefault()
    {
        var hotkeys = Start(_rig.CreateModel());
        Assert.Empty(_keys.Registered);
        Assert.All(hotkeys.Rows, row => Assert.Equal("Not set", row.KeysText));
    }

    [Fact]
    public void RecordedKeysAreRegisteredSavedAndCleared()
    {
        var hotkeys = Start(_rig.CreateModel());
        Record(hotkeys, HotkeyAction.Next, Right);
        Assert.Equal(Right, Assert.Single(_keys.Registered).Value);
        Assert.Equal(Right, HotkeySettings.Load(_path).Gestures[HotkeyAction.Next]);

        hotkeys.Clear(Row(hotkeys, HotkeyAction.Next));
        Assert.Empty(_keys.Registered);
        Assert.Empty(HotkeySettings.Load(_path).Gestures);
    }

    [Fact]
    public void NoShortcutRunsWhileRecordingAndCancelBringsThemBack()
    {
        var model = _rig.CreateModel();
        var hotkeys = Start(model);
        Record(hotkeys, HotkeyAction.SwitchCompare, Right);
        var status = model.Status;

        hotkeys.BeginRecording(Row(hotkeys, HotkeyAction.Next));
        Assert.Empty(_keys.Registered);
        _keys.Press((int)HotkeyAction.SwitchCompare + 1);
        Assert.Equal(status, model.Status);

        hotkeys.CancelRecording();
        Assert.Equal(Right, Assert.Single(_keys.Registered).Value);
        Assert.False(Row(hotkeys, HotkeyAction.Next).HasGesture);
    }

    [Fact]
    public void DuplicatesInsideWolfEqAreRejected()
    {
        var hotkeys = Start(_rig.CreateModel());
        Record(hotkeys, HotkeyAction.Next, Right);
        var row = Row(hotkeys, HotkeyAction.Previous);
        hotkeys.BeginRecording(row);
        Assert.False(hotkeys.Preview(Right));
        Assert.True(row.IsProblem);
        Assert.Contains("Next slot or preset", row.Message);
        hotkeys.Commit();
        Assert.True(row.IsRecording);
        Assert.False(row.HasGesture);
    }

    [Fact]
    public void KeysOwnedByAnotherAppAreRefusedAndTheOldOnesKept()
    {
        var hotkeys = Start(_rig.CreateModel());
        Record(hotkeys, HotkeyAction.Next, Right);
        _keys.OwnedElsewhere.Add(Left);
        Record(hotkeys, HotkeyAction.Next, Left);

        var row = Row(hotkeys, HotkeyAction.Next);
        Assert.Equal(Right, row.Gesture);
        Assert.Contains("already used by another app", row.Message);
        Assert.Equal(Right, Assert.Single(_keys.Registered).Value);
        Assert.Equal(Right, HotkeySettings.Load(_path).Gestures[HotkeyAction.Next]);
    }

    [Fact]
    public void SavedKeysTakenByAnotherAppAreShownAsNotWorking()
    {
        Record(Start(_rig.CreateModel()), HotkeyAction.Next, Right);
        var later = new FakeHotkeyRegistrar();
        later.OwnedElsewhere.Add(Right);
        var model = _rig.CreateModel();
        model.StartHotkeys(later, settings: HotkeySettings.Load(_path));

        var row = Row(model.Hotkeys, HotkeyAction.Next);
        Assert.Equal(Right, row.Gesture);
        Assert.StartsWith("Not working", row.Message);
        Assert.Empty(later.Registered);
    }

    [Fact]
    public void QuittingReleasesTheKeys()
    {
        var hotkeys = Start(_rig.CreateModel());
        Record(hotkeys, HotkeyAction.Next, Right);
        hotkeys.Dispose();
        Assert.Empty(_keys.Registered);
    }

    [Fact]
    public void NextAndPreviousStepThroughUserSlotsAndWrap()
    {
        var (model, switched) = ConnectedModel();
        var slots = model.DeviceUserPresets.ToList();
        SetConfirmedSlot(model, slots[0].PresetId);
        Run(model, HotkeyAction.Next);
        Run(model, HotkeyAction.Previous);
        SetConfirmedSlot(model, slots[^1].PresetId);
        Run(model, HotkeyAction.Next);
        Assert.Equal([slots[1], slots[^1], slots[0]], switched);
    }

    [Fact]
    public void BlockedSlotSwitchesNeverPromptOrSwitch()
    {
        var (model, switched) = ConnectedModel();
        model.ConfirmDialog = (_, _) => throw new InvalidOperationException("A shortcut must not open a dialog.");

        model.EditorSession.NotifyEdit();
        Run(model, HotkeyAction.Next);
        Assert.Contains("unsaved changes", model.Status);
        Assert.True(model.EditorSession.WouldReplaceUnsavedEdits);
        model.EditorSession.NotifySavedToLibrary();

        Set(model, nameof(MainViewModel.IsDeviceBusy), true);
        Run(model, HotkeyAction.Next);
        Set(model, nameof(MainViewModel.IsDeviceBusy), false);

        Set(model, nameof(MainViewModel.IsDeviceConnected), false);
        Run(model, HotkeyAction.Next);
        Assert.Contains("No device", model.Status);
        Assert.Empty(switched);
    }

    [Fact]
    public void PressesMadeDuringASwitchAreDropped()
    {
        var (model, switched) = ConnectedModel();
        Start(model);
        var pressed = Environment.TickCount - 500;
        Set(model, nameof(MainViewModel.IsDeviceBusy), true);
        Set(model, nameof(MainViewModel.IsDeviceBusy), false);
        for (var i = 0; i < 5; i++) model.RunHotkey(HotkeyAction.Next, pressed + i);
        Assert.Empty(switched);
        model.RunHotkey(HotkeyAction.Next, Environment.TickCount + 1);
        Assert.Single(switched);
    }

    [Fact]
    public void AnOpenDialogBlocksShortcuts()
    {
        var (model, switched) = ConnectedModel();
        string? reason = "A WolfEQ window is waiting for you.";
        model.StartHotkeys(_keys, () => reason, HotkeySettings.Load(_path));
        Run(model, HotkeyAction.Next);
        Assert.Empty(switched);
        Assert.Contains(reason, model.Status);
        reason = null;
        Run(model, HotkeyAction.Next);
        Assert.Single(switched);
    }

    [Fact]
    public async Task SoftwareEqShortcutsStepPresetsAndToggle()
    {
        var model = await _rig.CreateSystemEqModelAsync();
        model.ConfirmDialog = (_, _) => throw new InvalidOperationException("A shortcut must not open a dialog.");
        while (model.Presets.Count > 0) model.Presets.RemoveAt(0);
        var a = SystemEqTestRig.Preset("A", 1, -1);
        var b = SystemEqTestRig.Preset("B", 2, -2);
        var c = SystemEqTestRig.Preset("C", 3, -3);
        c.IsFavorite = true;
        foreach (var preset in new[] { a, b, c }) model.Presets.Add(preset);
        Assert.True(model.TryOpenTrayQuickPreset(c));

        Run(model, HotkeyAction.Next);
        Assert.Same(a, model.SelectedPreset);
        Run(model, HotkeyAction.Previous);
        Run(model, HotkeyAction.Previous);
        Assert.Same(b, model.SelectedPreset);

        model.EditorSession.NotifyEdit();
        Run(model, HotkeyAction.Next);
        Assert.Same(b, model.SelectedPreset);
        Assert.True(model.EditorSession.WouldReplaceUnsavedEdits);

        Run(model, HotkeyAction.ToggleSoftwareEq);
        Assert.True(model.SystemEqBypassed);
        Run(model, HotkeyAction.ToggleSoftwareEq);
        Assert.False(model.SystemEqBypassed);
        await model.FlushSystemEqApplyAsync();
    }

    [Fact]
    public void HardwareModeIgnoresTheSoftwareEqShortcutAndEmptyCompare()
    {
        var (model, _) = ConnectedModel();
        Run(model, HotkeyAction.ToggleSoftwareEq);
        Assert.False(model.SystemEqBypassed);
        Assert.Contains("only works in Software EQ", model.Status);
        var presets = model.Presets.Count;
        Run(model, HotkeyAction.SwitchCompare);
        Assert.Contains("no saved EQ", model.Status);
        Assert.Equal(presets, model.Presets.Count);
    }

    private (MainViewModel Model, List<DeviceUserPresetOption> Switched) ConnectedModel()
    {
        var model = _rig.CreateModel();
        model.SelectedDeviceProfile = FiioDeviceProfiles.K13R2R;
        var switched = new List<DeviceUserPresetOption>();
        model.HotkeySlotSwitchOverride = switched.Add;
        Set(model, nameof(MainViewModel.IsDeviceConnected), true);
        return (model, switched);
    }

    private HotkeysViewModel Start(MainViewModel model)
    {
        model.StartHotkeys(_keys, settings: HotkeySettings.Load(_path));
        return model.Hotkeys;
    }

    private static void Run(MainViewModel model, HotkeyAction action) => model.RunHotkey(action, Environment.TickCount + 1);

    private static HotkeyRow Row(HotkeysViewModel hotkeys, HotkeyAction action) => hotkeys.Rows.Single(row => row.Action == action);

    private static void Record(HotkeysViewModel hotkeys, HotkeyAction action, HotkeyGesture gesture)
    {
        hotkeys.BeginRecording(Row(hotkeys, action));
        Assert.True(hotkeys.Preview(gesture));
        hotkeys.Commit();
        Assert.False(hotkeys.IsRecording);
    }

    private static void Set(MainViewModel model, string property, object value)
        => typeof(MainViewModel).GetProperty(property)!.GetSetMethod(true)!.Invoke(model, [value]);

    private static void SetConfirmedSlot(MainViewModel model, byte presetId)
        => typeof(MainViewModel).GetField("_confirmedDevicePresetId", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, presetId);

    public void Dispose()
    {
        _rig.Dispose();
        File.Delete(_path);
    }
}

/// <summary>Stands in for Windows; tests must never register real shortcuts.</summary>
internal sealed class FakeHotkeyRegistrar : IHotkeyRegistrar
{
    public Dictionary<int, HotkeyGesture> Registered { get; } = [];
    public HashSet<HotkeyGesture> OwnedElsewhere { get; } = [];
    public event Action<int, int>? Pressed;

    public HotkeyRegistration Register(int id, HotkeyGesture gesture)
    {
        if (OwnedElsewhere.Contains(gesture) || Registered.ContainsValue(gesture)) return HotkeyRegistration.InUse;
        Registered.Add(id, gesture);
        return HotkeyRegistration.Registered;
    }

    public void Unregister(int id) => Registered.Remove(id);
    public void Press(int id) => Pressed?.Invoke(id, Environment.TickCount + 1);
    public void Dispose() => Registered.Clear();
}
