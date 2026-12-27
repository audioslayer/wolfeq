using System.IO;
using System.Windows.Threading;
using WolfEQ.Models;
using WolfEQ.Services.SystemEq;

namespace WolfEQ.ViewModels;

/// <summary>
/// Software EQ only: opens the preset chosen for an output when that output becomes the Windows
/// default. It never replaces unsaved edits, never ticks an output and never asks anything: when it
/// can't switch it says why and waits for the next output change.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Windows raises one event per role, and unplugging a DAC can move the default twice.</summary>
    private const int OutputChangeDebounceMilliseconds = 500;

    private OutputPresetSettings _outputPresets = null!;
    private DispatcherTimer _outputChangeTimer = null!;
    private bool _outputSwitchingStarted;
    private bool _outputChangePending;
    private EqPreset? _presetAtOutputChange;
    private int _automationPicksAtOutputChange;
    private int _automationPresetPicks;
    private string _outputPresetMessage = string.Empty;
    private Task _outputPresetTask = Task.CompletedTask;

    /// <summary>Master switch, off by default. Turning it on changes nothing until the output changes.</summary>
    public bool OutputPresetSwitchingEnabled
    {
        get => _outputPresets.Enabled;
        set
        {
            if (_outputPresets.Enabled == value)
            {
                return;
            }

            _outputPresets.Enabled = value;
            SaveOutputPresetSettings();
            OutputPresetMessage = string.Empty;
            OnPropertyChanged();
            FollowDefaultOutput();
            UpdateSystemEqStatus();
        }
    }

    /// <summary>What happened at the last output change; empty when there is nothing to say.</summary>
    public string OutputPresetMessage
    {
        get => _outputPresetMessage;
        private set => SetField(ref _outputPresetMessage, value);
    }

    /// <summary>The latest output check (tests await it).</summary>
    internal Task OutputPresetTask => _outputPresetTask;

    /// <summary>The Windows default output when Software EQ is not ticked for it, while switching is on.</summary>
    private SystemEqEndpointOption? DefaultOutputWithoutSystemEq => _outputPresets.Enabled
        ? SystemEqEndpoints.FirstOrDefault(endpoint => endpoint.IsDefault && !endpoint.IsSelected)
        : null;

    private void InitializeOutputPresets()
    {
        _outputPresets = OutputPresetSettings.Load(Path.Combine(
            Path.GetDirectoryName(_systemEqSettings.FilePath) ?? string.Empty, OutputPresetSettings.FileName));
        _outputChangeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(OutputChangeDebounceMilliseconds)
        };
        _outputChangeTimer.Tick += (_, _) =>
        {
            _outputChangeTimer.Stop();
            _outputPresetTask = CheckDefaultOutputAsync(mayOpenPreset: true);
        };
        Presets.CollectionChanged += (_, _) => RefreshOutputPresetChoices();
    }

    /// <summary>
    /// Called once the editor window is up, so one-shot command-line runs never listen or switch.
    /// If Windows changed its default output while WolfEQ was closed, that counts as a change now.
    /// </summary>
    public void StartOutputPresetSwitching()
    {
        if (_outputSwitchingStarted)
        {
            return;
        }

        _outputSwitchingStarted = true;
        FollowDefaultOutput(isStartup: true);
    }

    public void StopOutputPresetSwitching()
    {
        _outputSwitchingStarted = false;
        FollowDefaultOutput();
    }

    /// <summary>Listens only while the switch is on and Software EQ is selected.</summary>
    private void FollowDefaultOutput(bool isStartup = false)
    {
        if (_systemEq.OutputWatcher is not { } watcher)
        {
            return;
        }

        watcher.DefaultOutputChanged -= OnDefaultOutputChanged;
        if (!CanFollowDefaultOutput)
        {
            watcher.Stop();
            _outputChangeTimer.Stop();
            _outputChangePending = false;
            OutputPresetMessage = string.Empty;
            return;
        }

        watcher.DefaultOutputChanged += OnDefaultOutputChanged;
        if (!watcher.Start())
        {
            ReportOutputPreset("WolfEQ can't tell when the Windows output changes, so presets won't switch on their own.");
            return;
        }

        NoteOutputChange();
        _outputPresetTask = CheckDefaultOutputAsync(mayOpenPreset: isStartup && !_systemEqHoldStartupApply);
    }

    private bool CanFollowDefaultOutput => _outputSwitchingStarted && _outputPresets.Enabled && IsSystemEqSelected;

    private void OnDefaultOutputChanged()
        // Raised on a COM thread: hand over to the UI thread without waiting for it.
        => _outputChangeTimer.Dispatcher.BeginInvoke(() =>
        {
            if (!CanFollowDefaultOutput)
            {
                return;
            }

            NoteOutputChange();
            _outputChangeTimer.Stop();
            _outputChangeTimer.Start();
        });

    /// <summary>Remembers what was open when the change began; a preset picked after that wins.</summary>
    private void NoteOutputChange()
    {
        if (_outputChangePending)
        {
            return;
        }

        _outputChangePending = true;
        _presetAtOutputChange = SelectedPreset;
        _automationPicksAtOutputChange = _automationPresetPicks;
    }

    private async Task CheckDefaultOutputAsync(bool mayOpenPreset)
    {
        // Shared with automation, so a command and an output change never interleave.
        await _systemEqAutomationGate.WaitAsync();
        try
        {
            await _systemEqRefreshTask;
            if (!CanFollowDefaultOutput)
            {
                return;
            }

            // Taken now: another change can start while this one is still being handled.
            var presetBefore = _presetAtOutputChange;
            var automationPicksBefore = _automationPicksAtOutputChange;
            _outputChangePending = false;
            if (!await RebuildSystemEqEndpointsAsync(++_systemEqRefreshGeneration))
            {
                await _systemEqRefreshTask;
            }

            if (SystemEqState == SystemEqState.NeedsDeviceSelection && SystemEqEndpoints.Any(endpoint => endpoint.IsApoActive))
            {
                await StartSystemEqRefresh();
            }

            if (!CanFollowDefaultOutput || SystemEqEndpoints.FirstOrDefault(endpoint => endpoint.IsDefault) is not { } output)
            {
                return;
            }

            var previousId = _outputPresets.LastOutputId;
            if (string.Equals(previousId, output.Id, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _outputPresets.LastOutputId = output.Id;
            SaveOutputPresetSettings();
            if (mayOpenPreset && previousId is not null)
            {
                var pickedMeanwhile = !ReferenceEquals(presetBefore, SelectedPreset) || automationPicksBefore != _automationPresetPicks;
                await OpenPresetForOutputAsync(output, pickedMeanwhile);
            }
        }
        catch (Exception ex)
        {
            AddLog($"Preset switching for the Windows output failed: {ex.Message}");
        }
        finally
        {
            _systemEqAutomationGate.Release();
        }
    }

    private async Task OpenPresetForOutputAsync(SystemEqEndpointOption output, bool pickedMeanwhile)
    {
        OutputPresetMessage = string.Empty;
        var name = _outputPresets.PresetNameFor(output.Id);
        if (!output.IsSelected)
        {
            ReportOutputPreset(name is null
                ? $"Software EQ is off for {output.Name}."
                : $"Software EQ is off for {output.Name}. Tick it under Outputs to use \"{name}\".");
            return;
        }

        if (name is null)
        {
            return;
        }

        if (pickedMeanwhile)
        {
            AddLog($"Output is now {output.Name}. Kept the preset that was just opened.");
            return;
        }

        var preset = FindLibraryPreset(name);
        var reason = preset is null ? $"\"{name}\" is not in your library"
            : _systemEqApplyHalted || SystemEqState != SystemEqState.Active ? "Software EQ is not running"
            : output.EnhancementsDisabled ? "audio enhancements are turned off for it"
            : !output.IsApoActive ? "Equalizer APO isn't active on it"
            : EditorSession.WouldReplaceUnsavedEdits ? "you have unsaved changes"
            : null;
        if (preset is null || reason is not null)
        {
            ReportOutputPreset($"Output is now {output.Name}. Preset not switched: {reason}.");
            return;
        }

        OpenPresetQuietly(preset);
        _systemEqHoldStartupApply = false;
        var result = await ApplySystemEqNowAsync();
        ReportOutputPreset(!result.Succeeded
            ? $"Opened \"{preset.Name}\" for {output.Name}, but it could not be applied: {result.Message}"
            : SystemEqBypassed
                ? $"Opened \"{preset.Name}\" for {output.Name}. Software EQ is still bypassed."
                : $"Using \"{preset.Name}\" for {output.Name}.");
    }

    /// <summary>
    /// Opens a preset nobody clicked. The caller has checked for unsaved edits, so no dialog can
    /// appear, and the switch alone must not make WolfEQ ask about unsaved changes on quit.
    /// </summary>
    private void OpenPresetQuietly(EqPreset preset)
    {
        if (ReferenceEquals(preset, SelectedPreset))
        {
            return;
        }

        if (ReferenceEquals(_presetAtOutputChange, SelectedPreset))
        {
            // A further change that is already waiting must not mistake this for the user's pick.
            _presetAtOutputChange = preset;
        }

        var libraryFollowsEditor = ReferenceEquals(LibrarySelection, SelectedPreset);
        var wasLibraryDirty = IsProfileLibraryDirty;
        SelectPresetInternal(preset);
        EditorSession.NotifyLoadedFromLibrary();
        if (libraryFollowsEditor)
        {
            LibrarySelection = preset;
        }

        if (!wasLibraryDirty)
        {
            _savedSelectedPreset = SelectedPreset;
            IsProfileLibraryDirty = false;
        }
    }

    private void ReportOutputPreset(string message)
    {
        OutputPresetMessage = message;
        Status = message;
        AddLog(message);
    }

    private EqPreset? FindLibraryPreset(string name)
        => Presets.FirstOrDefault(preset => IsPresetNamed(preset, name));

    private static bool IsPresetNamed(EqPreset preset, string name)
        => string.Equals(preset.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Outputs keep pointing at a preset when it is renamed. Called after the name changed.</summary>
    private void RenameOutputPresets(EqPreset preset, string oldName)
    {
        // Imports can leave two presets with one name. The first one is what the outputs use, so
        // renaming a later one must not take them along.
        var other = FindLibraryPreset(oldName);
        if (other is not null && Presets.IndexOf(other) < Presets.IndexOf(preset))
        {
            return;
        }

        var affected = _outputPresets.Outputs
            .Where(output => string.Equals(output.PresetName.Trim(), oldName.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var output in affected)
        {
            output.PresetName = preset.Name;
        }

        if (affected.Count > 0)
        {
            SaveOutputPresetSettings();
        }

        RefreshOutputPresetChoices();
    }

    #region Output rows

    /// <summary>Called for every row while the output list is rebuilt.</summary>
    private void AttachOutputPreset(SystemEqEndpointOption option)
    {
        SetOutputPresetChoices(option, BuildOutputPresetChoices());
        option.PresetPicked += picked =>
        {
            OutputPresetMessage = string.Empty;
            _outputPresets.Assign(picked.Id, picked.SelectedPresetChoice.PresetName);
            SaveOutputPresetSettings();
            // Drops a "not in library" entry once something else is picked.
            SetOutputPresetChoices(picked, BuildOutputPresetChoices());
        };
        option.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemEqEndpointOption.IsSelected))
            {
                OutputPresetMessage = string.Empty;
                UpdateOutputPresetNote(option);
            }
        };
    }

    private void RefreshOutputPresetChoices()
    {
        if (SystemEqEndpoints.Count == 0)
        {
            return;
        }

        var choices = BuildOutputPresetChoices();
        foreach (var option in SystemEqEndpoints)
        {
            SetOutputPresetChoices(option, choices);
        }
    }

    private List<OutputPresetChoice> BuildOutputPresetChoices()
        => Presets.Select(preset => preset.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new OutputPresetChoice(name, name))
            .Prepend(OutputPresetChoice.NoChange)
            .ToList();

    private void SetOutputPresetChoices(SystemEqEndpointOption option, IReadOnlyList<OutputPresetChoice> choices)
    {
        var selected = OutputPresetChoice.NoChange;
        if (_outputPresets.PresetNameFor(option.Id)?.Trim() is { } name)
        {
            var match = choices.FirstOrDefault(choice => string.Equals(choice.PresetName, name, StringComparison.OrdinalIgnoreCase));
            selected = match ?? new OutputPresetChoice(name, $"{name} (not in library)", IsMissing: true);
            if (match is null)
            {
                choices = [.. choices, selected];
            }
        }

        option.SetPresetChoices(choices, selected);
        UpdateOutputPresetNote(option);
    }

    private static void UpdateOutputPresetNote(SystemEqEndpointOption option)
        => option.PresetNote = option.SelectedPresetChoice switch
        {
            { PresetName: null } => string.Empty,
            { IsMissing: true } => "This preset is gone, so the EQ won't change. Pick another one.",
            _ when !option.IsSelected => "Tick this output to use its preset.",
            _ => string.Empty
        };

    #endregion

    private void SaveOutputPresetSettings()
    {
        try
        {
            _outputPresets.Save();
        }
        catch (Exception ex)
        {
            AddLog($"Output presets could not be saved: {ex.Message}");
        }
    }
}
