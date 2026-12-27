using System.IO;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using WolfEQ.Models;
using WolfEQ.Services;
using WolfEQ.Services.SystemEq;
using WolfEQ.ViewModels;
using Xunit;

namespace WolfEQ.Tests;

public sealed class OutputPresetTests : IDisposable
{
    private const string HeadphonesId = "{0.0.0.00000000}.{11111111-1111-1111-1111-111111111111}";
    private const string K13Id = "{0.0.0.00000000}.{22222222-2222-2222-2222-222222222222}";
    private const string K13Guid = "{22222222-2222-2222-2222-222222222222}";

    private readonly SystemEqTestRig _rig = new();
    private readonly FakeOutputWatcher _watcher = new();

    public void Dispose() => _rig.Dispose();

    private MainViewModel CreateModel()
        => new(new LocalPresetLibraryService(_rig.LibraryPath), _rig.Services with { OutputWatcher = _watcher }, _rig.SettingsPath);

    /// <summary>Both outputs ticked, "Desk" chosen for the K13, headphones the Windows default.</summary>
    private async Task<(MainViewModel Model, EqPreset Desk)> CreateReadyModelAsync(bool tickK13 = true)
    {
        var model = CreateModel();
        var desk = SystemEqTestRig.Preset("Desk", gainDb: 3, preampDb: -3);
        model.Presets.Add(desk);
        model.SaveToLibraryCommand.Execute(null);
        model.SelectedDeviceProfile = SystemEqProfiles.WindowsSystemEq;
        Row(model, HeadphonesId).IsSelected = true;
        Row(model, K13Id).IsSelected = tickK13;
        model.StartOutputPresetSwitching();
        model.OutputPresetSwitchingEnabled = true;
        await model.OutputPresetTask;
        Pick(model, K13Id, "Desk");
        await model.FlushSystemEqApplyAsync();
        _rig.Backend.Applies.Clear();
        return (model, desk);
    }

    private static SystemEqEndpointOption Row(MainViewModel model, string id) => model.SystemEqEndpoints.Single(row => row.Id == id);

    private static void Pick(MainViewModel model, string id, string preset)
        => Row(model, id).SelectedPresetChoice = Row(model, id).PresetChoices.Single(choice => choice.PresetName == preset);

    private void SetDefault(string id)
    {
        for (var i = 0; i < _rig.Catalog.Endpoints.Count; i++)
        {
            _rig.Catalog.Endpoints[i] = _rig.Catalog.Endpoints[i] with { IsDefault = _rig.Catalog.Endpoints[i].Id == id };
        }
    }

    /// <summary>Raises the change as Windows does (other threads, several times) and runs the UI loop until it settles.</summary>
    private void ChangeDefault(MainViewModel model, string id, Action? duringDebounce = null)
    {
        SetDefault(id);
        Task.Run(() => { for (var i = 0; i < 3; i++) _watcher.Raise(); }).Wait();
        Pump(() => false, TimeSpan.FromMilliseconds(50));
        duringDebounce?.Invoke();
        // Longer than the debounce, then until the check itself is done.
        Pump(() => false, TimeSpan.FromMilliseconds(600));
        Assert.True(Pump(() => model.OutputPresetTask.IsCompleted, TimeSpan.FromSeconds(5)));
    }

    private static bool Pump(Func<bool> done, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!done())
        {
            if (DateTime.UtcNow > deadline) return false;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        return true;
    }

    /// <summary>The model's timers belong to the thread that made it, so each check stays on one thread.</summary>
    private static void OnUiThread(Action check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { check(); }
            catch (Exception ex) { failure = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void WithModel(Action<MainViewModel, EqPreset> check, bool tickK13 = true) => OnUiThread(() =>
    {
        var (model, desk) = CreateReadyModelAsync(tickK13).GetAwaiter().GetResult();
        check(model, desk);
    });

    [Fact]
    public void OffByDefaultAndNeverListensUntilTurnedOn()
    {
        var model = CreateModel();
        model.SelectedDeviceProfile = SystemEqProfiles.WindowsSystemEq;
        model.StartOutputPresetSwitching();

        Assert.False(model.OutputPresetSwitchingEnabled);
        Assert.False(_watcher.IsRunning);
        model.OutputPresetSwitchingEnabled = true;
        Assert.True(_watcher.IsRunning);
        model.SelectedDeviceProfile = FiioDeviceProfiles.K13R2R;
        Assert.False(_watcher.IsRunning);
        model.SelectedDeviceProfile = SystemEqProfiles.WindowsSystemEq;
        Assert.True(_watcher.IsRunning);
        model.StopOutputPresetSwitching();
        Assert.False(_watcher.IsRunning);
    }

    [Fact]
    public void ABurstOfChangesOpensTheOutputsPresetOnceAndReachesThatOutput() => WithModel((model, desk) =>
    {
        ChangeDefault(model, K13Id);

        Assert.Same(desk, model.SelectedPreset);
        var apply = Assert.Single(_rig.Backend.Applies);
        Assert.Equal(3, apply.Preset.Bands[0].GainDb);
        Assert.Contains(K13Guid, apply.EndpointGuids);
        Assert.Equal("Using \"Desk\" for Speakers (FiiO K13 R2R).", model.OutputPresetMessage);
        // The user edited nothing, so quitting must not ask about unsaved changes.
        Assert.False(model.HasUnsavedTrayEdits);
    });

    [Fact]
    public void NoChangeLeavesTheEqAlone() => WithModel((model, desk) =>
    {
        ChangeDefault(model, K13Id);
        _rig.Backend.Applies.Clear();
        ChangeDefault(model, HeadphonesId);

        Assert.Same(desk, model.SelectedPreset);
        Assert.Empty(_rig.Backend.Applies);
        Assert.Empty(model.OutputPresetMessage);
    });

    [Fact]
    public void UnsavedEditsAreKeptWithoutADialogAndNotRetriedAfterSaving() => WithModel((model, desk) =>
    {
        model.ConfirmDialog = (_, _) => throw new InvalidOperationException("No dialog may appear.");
        var open = model.SelectedPreset;
        model.Bands[0].GainDb = 7;

        ChangeDefault(model, K13Id);

        Assert.Same(open, model.SelectedPreset);
        Assert.Equal(7, model.Bands[0].GainDb);
        Assert.Contains("you have unsaved changes", model.Status);

        model.SaveToLibraryCommand.Execute(null);
        Pump(() => false, TimeSpan.FromMilliseconds(700));
        Assert.Same(open, model.SelectedPreset);

        ChangeDefault(model, HeadphonesId);
        ChangeDefault(model, K13Id);
        Assert.Same(desk, model.SelectedPreset);
    });

    [Fact]
    public void AnUntickedOutputIsNotTickedAndSaysSoftwareEqIsOff() => WithModel((model, desk) =>
    {
        ChangeDefault(model, K13Id);

        Assert.NotSame(desk, model.SelectedPreset);
        Assert.False(Row(model, K13Id).IsSelected);
        Assert.Empty(_rig.Backend.Applies);
        Assert.Equal("Software EQ is off for Speakers (FiiO K13 R2R)", model.SystemEqStatusText);
        Assert.Equal(ConnectionTone.Idle, model.ConnectionTone);
        Assert.Contains("Tick it under Outputs", model.OutputPresetMessage);

        Row(model, K13Id).IsSelected = true;
        Assert.Equal("Software EQ on 2 outputs", model.SystemEqStatusText);
        Assert.Empty(model.OutputPresetMessage);
    }, tickK13: false);

    [Fact]
    public void AnOutputEqualizerApoCannotReachKeepsTheCurrentPreset() => WithModel((model, desk) =>
    {
        _rig.EndpointHealth[K13Guid] = new ApoEndpointStatus(false, false);
        ChangeDefault(model, K13Id);

        Assert.NotSame(desk, model.SelectedPreset);
        Assert.Contains("Equalizer APO isn't active on it", model.OutputPresetMessage);
    });

    [Fact]
    public void BypassStaysOn() => WithModel((model, desk) =>
    {
        model.SystemEqBypassed = true;
        ChangeDefault(model, K13Id);

        Assert.Same(desk, model.SelectedPreset);
        Assert.True(model.SystemEqBypassed);
        Assert.All(_rig.Backend.Applies, apply => Assert.True(apply.Bypassed));
        Assert.Contains("still bypassed", model.OutputPresetMessage);
    });

    [Fact]
    public void APresetPickedByACommandDuringTheChangeWins() => WithModel((model, desk) =>
    {
        var open = model.SelectedPreset!;
        ChangeDefault(model, K13Id, () =>
            Assert.Equal(0, model.ExecuteAutomationAsync(AutomationRequest.Parse(["--preset", open.Name])).GetAwaiter().GetResult().ExitCode));

        Assert.Same(open, model.SelectedPreset);
    });

    [Fact]
    public void ASecondChangeWhileTheFirstIsAppliedStillSwitches() => WithModel((model, desk) =>
    {
        var phones = SystemEqTestRig.Preset("Phones", gainDb: -2, preampDb: 0);
        model.Presets.Add(phones);
        Pick(model, HeadphonesId, "Phones");
        var gate = new TaskCompletionSource();
        _rig.Backend.ApplyGate = gate;

        SetDefault(K13Id);
        _watcher.Raise();
        Assert.True(Pump(() => ReferenceEquals(desk, model.SelectedPreset), TimeSpan.FromSeconds(5)));
        SetDefault(HeadphonesId);
        _watcher.Raise();
        Pump(() => false, TimeSpan.FromMilliseconds(700));
        gate.SetResult();

        Assert.True(Pump(() => ReferenceEquals(phones, model.SelectedPreset), TimeSpan.FromSeconds(5)));
        Assert.True(Pump(() => _rig.Backend.Applies[^1].Preset.Bands[0].GainDb == -2, TimeSpan.FromSeconds(5)));
    });

    [Fact]
    public void RenameFollowsAndDeleteMeansNoChange() => WithModel((model, desk) =>
    {
        Assert.True(model.RenameLibraryPreset(desk, "Desk speakers"));
        Assert.Equal("Desk speakers", Row(model, K13Id).SelectedPresetChoice.PresetName);
        Assert.Equal("Desk speakers", LoadSaved().PresetNameFor(K13Id));

        model.LibrarySelection = desk;
        model.ConfirmationDialog = _ => true;
        model.DeletePresetCommand.Execute(null);
        Assert.Equal("Desk speakers (not in library)", Row(model, K13Id).SelectedPresetChoice.Label);
        Assert.NotEmpty(Row(model, K13Id).PresetNote);

        var open = model.SelectedPreset;
        ChangeDefault(model, K13Id);
        Assert.Same(open, model.SelectedPreset);
        Assert.Contains("is not in your library", model.OutputPresetMessage);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartupOnlySwitchesWhenTheDefaultChangedWhileClosed(bool changedWhileClosed) => WithModel((first, _) =>
    {
        // Something was applied before closing, so there is no startup hold.
        first.PreampDb = -1;
        first.FlushSystemEqApplyAsync().GetAwaiter().GetResult();
        first.SaveToLibraryCommand.Execute(null);
        Pick(first, HeadphonesId, "Desk");
        first.StopOutputPresetSwitching();
        if (changedWhileClosed) SetDefault(K13Id);

        var restarted = CreateModel();
        Assert.False(_watcher.IsRunning);
        restarted.StartOutputPresetSwitching();
        Assert.True(Pump(() => restarted.OutputPresetTask.IsCompleted, TimeSpan.FromSeconds(5)));

        Assert.Equal(changedWhileClosed, restarted.SelectedPreset?.Name == "Desk");
    });

    [Fact]
    public void StartupHoldIsRespected()
    {
        var settings = SystemEqSettings.Load(_rig.SettingsPath);
        settings.Selected = true;
        settings.EndpointIds = [HeadphonesId, K13Id];
        settings.Save();
        var saved = LoadSaved();
        saved.Enabled = true;
        saved.LastOutputId = HeadphonesId;
        saved.Assign(K13Id, "Flat");
        saved.Save();
        SetDefault(K13Id);

        var model = CreateModel();
        model.StartOutputPresetSwitching();

        Assert.True(model.OutputPresetTask.IsCompletedSuccessfully);
        Assert.False(model.HasPendingSystemEqApply);
        Assert.Empty(_rig.Backend.Applies);
    }

    [Fact]
    public void DamagedSettingsLoadAsDefaults()
    {
        var path = Path.Combine(Path.GetDirectoryName(_rig.SettingsPath)!, OutputPresetSettings.FileName);
        File.WriteAllText(path, "{ nope");
        Assert.False(OutputPresetSettings.Load(path).Enabled);
        File.WriteAllText(path, """{"enabled":true,"outputs":[null,{"endpointId":"","preset":"A"},{"endpointId":"x","preset":"B"}]}""");
        var loaded = OutputPresetSettings.Load(path);
        Assert.True(loaded.Enabled);
        Assert.Equal("B", loaded.PresetNameFor("X"));
        Assert.Single(loaded.Outputs);
    }

    [Fact]
    public void OnlyMultimediaPlaybackChangesAreReported()
    {
        using var watcher = new WindowsDefaultOutputWatcher();
        var raised = 0;
        watcher.DefaultOutputChanged += () => raised++;
        IMMNotificationClient client = watcher;

        client.OnDefaultDeviceChanged(DataFlow.Render, Role.Console, "a");
        client.OnDefaultDeviceChanged(DataFlow.Render, Role.Communications, "a");
        client.OnDefaultDeviceChanged(DataFlow.Capture, Role.Multimedia, "a");
        Assert.Equal(0, raised);
        client.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "a");
        Assert.Equal(1, raised);
    }

    private OutputPresetSettings LoadSaved()
        => OutputPresetSettings.Load(Path.Combine(Path.GetDirectoryName(_rig.SettingsPath)!, OutputPresetSettings.FileName));
}

internal sealed class FakeOutputWatcher : IDefaultOutputWatcher
{
    public event Action? DefaultOutputChanged;
    public bool IsRunning { get; private set; }

    public bool Start() => IsRunning = true;
    public void Stop() => IsRunning = false;
    public void Dispose() => Stop();
    public void Raise() => DefaultOutputChanged?.Invoke();
}
