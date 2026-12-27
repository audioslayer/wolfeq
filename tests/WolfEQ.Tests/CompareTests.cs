using System.IO;
using System.Reflection;
using WolfEQ.Models;
using WolfEQ.Services;
using WolfEQ.ViewModels;
using Xunit;

namespace WolfEQ.Tests;

public sealed class CompareTests : IDisposable
{
    private readonly SystemEqTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static void Call(MainViewModel model, string method, params object[] args)
        => typeof(MainViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, args);

    private static void Open(MainViewModel model, EqPreset preset)
    {
        if (!model.Presets.Contains(preset)) model.Presets.Add(preset);
        model.LibrarySelection = preset;
        Assert.True(model.TryOpenLibrarySelection());
    }

    private static string Curve(MainViewModel model)
        => $"{model.PreampDb}|" + string.Join("|", model.Bands.Select(b => $"{b.Number},{b.FrequencyHz},{b.GainDb},{b.Q},{b.Enabled}"));

    /// <summary>A is quiet, B is 3 dB louder and in the editor, matching is on.</summary>
    private async Task<(MainViewModel Model, EqPreset Quiet, EqPreset Loud)> MatchedAsync(double loudPreamp = -2)
    {
        var model = await _rig.CreateSystemEqModelAsync();
        var quiet = SystemEqTestRig.Preset("Quiet", 0, loudPreamp - 3);
        var loud = SystemEqTestRig.Preset("Loud", 0, loudPreamp);
        Open(model, quiet);
        model.CaptureCompareCommand.Execute(null);
        Open(model, loud);
        model.MatchCompareVolume = true;
        await model.FlushSystemEqApplyAsync();
        return (model, quiet, loud);
    }

    [Fact]
    public async Task LouderSideIsLoweredOnlyInTheOutput()
    {
        var (model, quiet, loud) = await MatchedAsync();

        Assert.Equal("B plays 3.0 dB quieter to match.", model.MatchVolumeText);
        Assert.Equal(-5, _rig.Backend.Applies[^1].Preset.PreampDb);
        Assert.Equal(-2, model.PreampDb);
        Assert.Equal(-2, loud.PreampDb);
        Assert.Equal(-2, Services.SystemEq.SystemEqSettings.Load(_rig.SettingsPath).LastApplied!.PreampDb);

        Assert.True(model.TrySaveNamedLibraryPreset("Loud", out _));
        Assert.Equal(-2, new LocalPresetLibraryService(_rig.LibraryPath).Load().Single(p => p.Name == "Loud").PreampDb);

        // The quieter side is never raised.
        model.SwapCompareCommand.Execute(null);
        await model.FlushSystemEqApplyAsync();
        Assert.Equal(-5, _rig.Backend.Applies[^1].Preset.PreampDb);
        Assert.Equal(-5, quiet.PreampDb);
        Assert.Equal("B plays 3.0 dB quieter to match.", model.MatchVolumeText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClearingOrTurningOffBringsBackTheRealPreamp(bool clear)
    {
        var (model, _, _) = await MatchedAsync();

        if (clear) model.ClearCompareCommand.Execute(null);
        else model.MatchCompareVolume = false;
        await model.FlushSystemEqApplyAsync();

        Assert.Equal(-2, _rig.Backend.Applies[^1].Preset.PreampDb);
        var count = _rig.Backend.Applies.Count;
        model.RestoreVolumeBeforeExit();
        Assert.Equal(count, _rig.Backend.Applies.Count);
    }

    [Fact]
    public async Task ExitWhileMatchedPutsTheRealPreampBack()
    {
        var (model, _, _) = await MatchedAsync();

        model.RestoreVolumeBeforeExit();

        Assert.Equal(-2, _rig.Backend.Applies[^1].Preset.PreampDb);
    }

    [Fact]
    public async Task ReductionStopsAtTheLowestPreampAndSaysSo()
    {
        var model = await _rig.CreateSystemEqModelAsync();
        Open(model, SystemEqTestRig.Preset("Cut", -10, -23));
        model.CaptureCompareCommand.Execute(null);
        Open(model, SystemEqTestRig.Preset("Flat low", 0, -23));
        model.MatchCompareVolume = true;
        await model.FlushSystemEqApplyAsync();

        Assert.Equal(-24, _rig.Backend.Applies[^1].Preset.PreampDb);
        Assert.StartsWith("B plays 1.0 dB quieter, as low as the preamp goes. It is still ", model.MatchVolumeText);
    }

    [Fact]
    public void HardwareCannotMatchAndSwitchingSendsNothing()
    {
        var model = _rig.CreateModel();
        Call(model, "SetConnectionState", true);
        Open(model, SystemEqTestRig.Preset("One", 0, -5));
        model.CaptureCompareCommand.Execute(null);
        Open(model, SystemEqTestRig.Preset("Two", 0, -2));

        model.MatchCompareVolume = true;
        model.SwapCompareCommand.Execute(null);

        Assert.False(model.MatchCompareVolume);
        Assert.Contains("Software EQ only", model.MatchVolumeText);
        Assert.Contains("B is about 3.0 dB louder", model.MatchVolumeText);
        Assert.Contains("Use Write", model.CompareStatus);
        Assert.False((bool)typeof(MainViewModel).GetField("_pendingLivePreampSync", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!);
        Assert.Empty(_rig.Backend.Applies);
    }

    [Fact]
    public void SwitchingKeepsEditsUndoAndSavedStateWithoutAddingPresets()
    {
        var model = _rig.CreateModel();
        var preset = SystemEqTestRig.Preset("Mine", 1, -3);
        Open(model, preset);
        Assert.True(model.TrySaveNamedLibraryPreset("Mine", out _));
        var count = model.Presets.Count;
        var before = Curve(model);
        model.CaptureCompareCommand.Execute(null);
        model.Bands[0].GainDb = 4;
        model.PreampDb = -6;
        var after = Curve(model);

        for (var round = 0; round < 3; round++)
        {
            model.SwapCompareCommand.Execute(null);
            Assert.Equal(before, Curve(model));
            Assert.True(model.IsCompareAActive);
            Assert.False(model.EditorSession.WouldReplaceUnsavedEdits);
            Assert.False(model.CanUndo);
            Assert.False(model.IsProfileLibraryDirty);
            Assert.True(model.HasUnsavedTrayEdits); // B is only held here, so quitting must still ask.

            model.SwapCompareCommand.Execute(null);
            Assert.Equal(after, Curve(model));
            Assert.True(model.IsCompareBActive);
            Assert.True(model.EditorSession.WouldReplaceUnsavedEdits);
            Assert.True(model.CanUndo);
        }

        Assert.Equal(count, model.Presets.Count);
        Assert.Equal("Mine", model.SelectedPreset!.Name);
        model.UndoCommand.Execute(null);
        Assert.Equal(before, Curve(model));
    }

    [Fact]
    public void DiscardingUnsavedSideAsksFirst()
    {
        var model = _rig.CreateModel();
        Open(model, SystemEqTestRig.Preset("Mine", 1, -3));
        Assert.True(model.TrySaveNamedLibraryPreset("Mine", out _));
        model.CaptureCompareCommand.Execute(null);
        model.Bands[0].GainDb = 4;
        model.SwapCompareCommand.Execute(null);
        var asked = 0;
        model.ConfirmationDialog = _ => { asked++; return false; };

        model.ClearCompareCommand.Execute(null);
        model.CaptureCompareCommand.Execute(null);

        Assert.Equal(2, asked);
        model.SwapCompareCommand.Execute(null);
        Assert.Equal(4, model.Bands[0].GainDb);
        // A is saved, so clearing now loses nothing.
        model.ClearCompareCommand.Execute(null);
        Assert.Equal(2, asked);
        Assert.False(model.HasComparePreset);
    }

    [Fact]
    public void SideWhosePresetWasDeletedComesBackAsUnsaved()
    {
        var model = _rig.CreateModel();
        var gone = SystemEqTestRig.Preset("Gone", 2, -4);
        Open(model, gone);
        var curve = Curve(model);
        model.CaptureCompareCommand.Execute(null);
        Open(model, SystemEqTestRig.Preset("Other", 0, 0));
        model.LibrarySelection = gone;
        model.DeletePresetCommand.Execute(null);
        var count = model.Presets.Count;

        model.SwapCompareCommand.Execute(null);

        Assert.Equal(curve, Curve(model));
        Assert.Null(model.SelectedPreset);
        Assert.True(model.EditorSession.WouldReplaceUnsavedEdits);
        Assert.Equal(count, model.Presets.Count);
    }

    [Fact]
    public void SlotContentReturnsInSyncOnlyIfTheDeviceWasNotUsed()
    {
        var model = _rig.CreateModel();
        Call(model, "SetConnectionState", true);
        Call(model, "DetachEditorFromLibrary");
        var slot = model.DeviceUserPresets[0].PresetId;
        model.EditorSession.NotifyLoadedFromSlot(slot);
        model.CaptureCompareCommand.Execute(null);
        Open(model, SystemEqTestRig.Preset("Other", 2, -2));
        model.SwapCompareCommand.Execute(null);
        Assert.Null(model.SelectedPreset);
        Assert.Equal(DeviceSyncState.InSync, model.EditorSession.DeviceSyncState);

        model.SwapCompareCommand.Execute(null);
        var busy = typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsDeviceBusy))!;
        busy.SetValue(model, true);
        var curve = Curve(model);
        model.SwapCompareCommand.Execute(null);
        Assert.Equal(curve, Curve(model));
        Assert.Contains("busy", model.Status);
        busy.SetValue(model, false);

        model.SwapCompareCommand.Execute(null);
        Assert.Equal(DeviceSyncState.Modified, model.EditorSession.DeviceSyncState);
    }

    /// <summary>"Mine" and "Other" are saved; A is "Mine", B is "Other" with an edit, and A is back in the editor.</summary>
    private MainViewModel HoldingAnEditedOther()
    {
        var model = _rig.CreateModel();
        Open(model, SystemEqTestRig.Preset("Other", 2, -2));
        Open(model, SystemEqTestRig.Preset("Mine", 1, -3));
        Assert.True(model.TrySaveNamedLibraryPreset("Mine", out _));
        model.CaptureCompareCommand.Execute(null);
        Open(model, model.Presets.Single(p => p.Name == "Other"));
        model.Bands[0].GainDb = 5;
        model.PreampDb = -7;
        model.SwapCompareCommand.Execute(null);
        Assert.Equal("Mine", model.SelectedPreset!.Name);
        return model;
    }

    [Fact]
    public void SavingOneSideDoesNotSaveTheOtherSidesEdits()
    {
        var model = HoldingAnEditedOther();

        model.SaveToLibraryCommand.Execute(null);

        var saved = new LocalPresetLibraryService(_rig.LibraryPath).Load().Single(p => p.Name == "Other");
        Assert.Equal(-2, saved.PreampDb);
        Assert.Equal(2, saved.Bands[0].GainDb);

        model.SwapCompareCommand.Execute(null);
        Assert.Equal(5, model.Bands[0].GainDb);
        Assert.Equal(-7, model.PreampDb);
        Assert.True(model.EditorSession.WouldReplaceUnsavedEdits);
    }

    [Fact]
    public void EditsHeldForAnotherPresetCountAsUnsaved()
    {
        var model = HoldingAnEditedOther();
        var asked = 0;
        model.ConfirmationDialog = _ => { asked++; return true; };

        Assert.True(model.CompareHoldsUnsavedEdits);
        model.ClearCompareCommand.Execute(null);

        Assert.Equal(1, asked);
        // Discarded means discarded: the preset is as it was saved.
        Open(model, model.Presets.Single(p => p.Name == "Other"));
        Assert.Equal(2, model.Bands[0].GainDb);
        Assert.Equal(-2, model.PreampDb);
    }

    [Fact]
    public void EditedAStillCountsAsUnsavedAfterOpeningAnotherPreset()
    {
        var model = _rig.CreateModel();
        Open(model, SystemEqTestRig.Preset("Other", 2, -2));
        Open(model, SystemEqTestRig.Preset("Mine", 1, -3));
        Assert.True(model.TrySaveNamedLibraryPreset("Mine", out _));
        model.Bands[0].GainDb = 5;
        model.CaptureCompareCommand.Execute(null);
        Open(model, model.Presets.Single(p => p.Name == "Other"));

        Assert.True(model.CompareHoldsUnsavedEdits);
    }

    [Fact]
    public void HeldEditsThatAreOnlyOnTheDeviceStillAskBeforeQuitting()
    {
        var model = _rig.CreateModel();
        Open(model, SystemEqTestRig.Preset("Mine", 1, -3));
        Assert.True(model.TrySaveNamedLibraryPreset("Mine", out _));
        var first = model.SelectedPreset!;
        Open(model, SystemEqTestRig.Preset("Other", 2, -2));
        Assert.True(model.TrySaveNamedLibraryPreset("Other", out _));
        model.CaptureCompareCommand.Execute(null);
        Open(model, first);
        model.Bands[0].GainDb = 5;
        model.EditorSession.NotifyWriteSucceeded(model.DeviceUserPresets[0].PresetId);

        model.SwapCompareCommand.Execute(null);

        Assert.True(model.HasUnsavedTrayEdits);
    }
}
