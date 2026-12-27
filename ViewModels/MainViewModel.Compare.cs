using System.ComponentModel;
using System.Windows.Input;
using WolfEQ.Models;
using WolfEQ.Services;
using WolfEQ.Services.SystemEq;

namespace WolfEQ.ViewModels;

/// <summary>
/// A/B compare. One side is in the editor, the other is held here with its own library link, undo history and
/// unsaved state, so switching never adds presets and never drops edits. "Match volume" lowers the louder side
/// only in what is sent to Equalizer APO; the editor's preamp, saved presets and exports never see it.
/// </summary>
public sealed partial class MainViewModel
{
    private sealed record CompareSide(
        EqPreset Content,
        EqPreset? LibraryPreset,
        bool HasEdits,
        bool LibraryDirty,
        DeviceSyncState SyncState,
        byte? SlotId,
        IReadOnlyList<EqPreset> Undo,
        IReadOnlyList<EqPreset> Redo);

    private CompareSide? _compareOther;
    private bool _isCompareEditorA;
    private bool _matchCompareVolume;
    // The device was used since the other side was put away, so that side may no longer match its slot.
    private bool _compareDeviceTouched;
    // The true curve behind a lowered one that Equalizer APO has now; null when APO has the real preamp.
    private EqPreset? _volumeMatchedOriginal;

    private void InitializeCompare() => PropertyChanged += OnCompareSourceChanged;

    /// <summary>The side that is not in the editor.</summary>
    public EqPreset? ComparePreset => _compareOther?.Content;
    public bool HasComparePreset => _compareOther is not null;
    public bool IsCompareAActive => HasComparePreset && _isCompareEditorA;
    public bool IsCompareBActive => HasComparePreset && !_isCompareEditorA;

    private string CompareEditorLetter => _isCompareEditorA ? "A" : "B";
    private string CompareOtherLetter => _isCompareEditorA ? "B" : "A";
    private bool IsCompareAudible => SystemEqState == SystemEqState.Active && !SystemEqBypassed;

    public string CompareStatus
    {
        get
        {
            if (_compareOther is not { } other)
            {
                return "Nothing to compare yet. Save the current EQ as A, then change it or open another preset.";
            }

            var text = $"{(IsCompareAudible ? "Playing" : "Editing")} {CompareEditorLetter}: {EditorContentDisplayName}\n"
                + $"{CompareOtherLetter}: {other.LibraryPreset?.Name ?? other.Content.Name}";
            return IsSystemEqSelected ? text : $"{text}\nSwitching changes the editor only. Use Write to hear it on your device.";
        }
    }

    public string CompareSwitchName => !HasComparePreset
        ? "Switch between A and B"
        : $"Switch to {CompareOtherLetter}. {(IsCompareAudible ? "Playing" : "Editing")} {CompareEditorLetter} now";

    public bool CanMatchCompareVolume => IsSystemEqSelected;

    /// <summary>Off at every start. Shown as off on hardware, where matching is not possible.</summary>
    public bool MatchCompareVolume
    {
        get => _matchCompareVolume && CanMatchCompareVolume;
        set
        {
            if (!CanMatchCompareVolume || !SetField(ref _matchCompareVolume, value))
            {
                return;
            }

            RaiseCompareProperties();
            if (HasComparePreset)
            {
                QueueSystemEqApply();
            }
        }
    }

    /// <summary>Editor loudness minus the other side's, to 0.1 dB. Zero without a comparison.</summary>
    private double CompareLoudnessDifferenceDb => _compareOther is { } other
        ? Math.Round(EqResponse.LoudnessDb(Bands, PreampDb) - EqResponse.LoudnessDb(other.Content.Bands, other.Content.PreampDb), 1)
        : 0;

    /// <summary>How far a side can be lowered before it reaches the lowest preamp.</summary>
    private double LimitVolumeReduction(double wantedDb, double preampDb)
        => Math.Round(Math.Clamp(wantedDb, 0, Math.Max(0, preampDb - SelectedDeviceProfile.MinPreampDb)), 1);

    public string MatchVolumeText
    {
        get
        {
            var difference = CompareLoudnessDifferenceDb;
            var louder = difference > 0 ? CompareEditorLetter : CompareOtherLetter;
            var amount = Math.Abs(difference);
            if (!CanMatchCompareVolume)
            {
                var reason = SelectedDeviceProfile.HasNoPreamp
                    ? $"Not available: {SelectedDeviceProfile.DisplayName} has no preamp to lower."
                    : "Works in Software EQ only. Your device could keep the lower preamp, so WolfEQ leaves it alone.";
                return amount > 0 ? $"{reason} {louder} is about {amount:0.0} dB louder." : reason;
            }

            if (_compareOther is not { } other)
            {
                return "The louder EQ often seems better. This plays the louder one quieter, so you compare the sound.";
            }

            if (SystemEqBypassed)
            {
                return "Software EQ is bypassed, so A and B sound the same.";
            }

            if (amount == 0)
            {
                return "A and B are equally loud.";
            }

            if (!MatchCompareVolume)
            {
                return $"{louder} is {amount:0.0} dB louder, which can make it seem better.";
            }

            var reduction = LimitVolumeReduction(amount, difference > 0 ? PreampDb : other.Content.PreampDb);
            return reduction < amount
                ? $"{louder} plays {reduction:0.0} dB quieter, as low as the preamp goes. It is still {amount - reduction:0.0} dB louder."
                : $"{louder} plays {reduction:0.0} dB quieter to match.";
        }
    }

    public bool ShowCompareMatchNote => HasComparePreset && MatchCompareVolume;

    /// <summary>
    /// True when the side that is not in the editor has edits that are not in the saved library. Compares with
    /// what was saved, because a preset in the list can still carry unsaved edits itself.
    /// </summary>
    internal bool CompareHoldsUnsavedEdits
        => _compareOther is { } other
           && (other.HasEdits || (other.LibraryDirty && other.LibraryPreset is not null))
           && !EditorCurveMatches(other.Content, BuildEditorPresetSnapshot())
           && !(ResolveComparePreset(other) is { } preset && _savedPresetSnapshots.TryGetValue(preset, out var saved)
                && EditorCurveMatches(other.Content, saved));

    private void CaptureComparePreset()
    {
        if (!ConfirmDiscardCompareSide("Save a new A?"))
        {
            return;
        }

        CommitEditHistoryNow();
        _compareOther = CaptureCompareSide();
        _compareDeviceTouched = false;
        _isCompareEditorA = false;
        OnCompareChanged($"Saved '{EditorContentDisplayName}' as A. Changes you make now are B.");
    }

    private void SwapComparePreset()
    {
        if (_compareOther is not { } incoming)
        {
            Status = "Nothing to compare yet. Save the current EQ as A first.";
            return;
        }

        if (IsDeviceBusy || _isSyncingLiveDeviceEq || _liveDeviceEqSyncTimer.IsEnabled)
        {
            Status = "Not switched: the device is still busy. Try again in a moment.";
            return;
        }

        CommitEditHistoryNow();
        var outgoing = CaptureCompareSide();
        var deviceTouched = _compareDeviceTouched;
        LoadCompareSide(incoming, deviceTouched);
        _compareOther = outgoing;
        _compareDeviceTouched = false;
        _isCompareEditorA = !_isCompareEditorA;
        _editGeneration++;
        QueueSystemEqApply();
        OnCompareChanged($"{(IsCompareAudible ? "Playing" : "Editing")} {CompareEditorLetter}: {EditorContentDisplayName}.");
    }

    private void ClearComparePreset()
    {
        if (_compareOther is null || !ConfirmDiscardCompareSide("Clear the comparison?"))
        {
            return;
        }

        _compareOther = null;
        _isCompareEditorA = false;
        if (MatchCompareVolume)
        {
            QueueSystemEqApply();
        }

        OnCompareChanged("Comparison cleared. Your current EQ stays.");
    }

    private bool ConfirmDiscardCompareSide(string title)
    {
        if (!CompareHoldsUnsavedEdits || Confirm(new ConfirmationRequest(
                title,
                $"{CompareOtherLetter} has changes that are not saved. They will be lost.",
                "Discard changes",
                IsDestructive: true)))
        {
            return true;
        }

        Status = $"Kept {CompareOtherLetter}. Switch to it to save its changes.";
        return false;
    }

    private void OnCompareChanged(string status)
    {
        Status = status;
        AddLog(status);
        OnPropertyChanged(nameof(ComparePreset));
        OnPropertyChanged(nameof(CompareDeltaText));
        // Also refreshes the rest of the compare properties.
        OnPropertyChanged(nameof(CompareDeltaHint));
        CommandManager.InvalidateRequerySuggested();
    }

    private void CommitEditHistoryNow()
    {
        if (_editHistoryTimer.IsEnabled)
        {
            _editHistoryTimer.Stop();
            CommitPendingEditHistory();
        }
    }

    private CompareSide CaptureCompareSide() => new(
        BuildEditorPresetSnapshot(),
        SelectedPreset,
        EditorSession.WouldReplaceUnsavedEdits,
        EditorSession.LibraryDirty,
        EditorSession.DeviceSyncState,
        EditorSession.TargetSlotId,
        _undoHistory.ToList(),
        _redoHistory.ToList());

    /// <summary>The library preset a side came from. Saving can replace the object, so fall back to its name.</summary>
    private EqPreset? ResolveComparePreset(CompareSide side)
        => side.LibraryPreset is not { } preset ? null
            : Presets.Contains(preset) ? preset
            : Presets.FirstOrDefault(candidate => string.Equals(candidate.Name, preset.Name, StringComparison.OrdinalIgnoreCase));

    private void LoadCompareSide(CompareSide side, bool deviceTouched)
    {
        var leaving = SelectedPreset;
        var preset = ResolveComparePreset(side);
        if (preset is null)
        {
            DetachEditorFromLibrary();
        }
        else if (!ReferenceEquals(preset, SelectedPreset))
        {
            SelectPresetInternal(preset);
        }

        if (leaving is not null && !ReferenceEquals(leaving, SelectedPreset))
        {
            RestoreSavedCurve(leaving);
        }

        // Like undo: loads in place, without marking an edit or sending anything to a device.
        _isLoadingPreset = true;
        UnwatchBands(Bands);
        try
        {
            Bands.Clear();
            foreach (var band in side.Content.Bands)
            {
                Bands.Add(band.Clone());
            }

            PreampDb = side.Content.PreampDb;
        }
        finally
        {
            WatchBands(Bands);
            _isLoadingPreset = false;
        }

        OnPropertyChanged(nameof(Bands));
        OnPropertyChanged(nameof(DeviceBandEditorTitle));
        OnPropertyChanged(nameof(BandCardWidth));
        OnPropertyChanged(nameof(SupportsK13PresetTools));
        RefreshHeadroomProperties();

        ResetEditHistory();
        _undoHistory.AddRange(side.Undo);
        _redoHistory.AddRange(side.Redo);
        RaiseEditHistoryCanExecuteChanged();
        RestoreCompareSession(side, preset, deviceTouched);
    }

    private void RestoreCompareSession(CompareSide side, EqPreset? preset, bool deviceTouched)
    {
        var hasEdits = side.HasEdits;
        var libraryDirty = side.LibraryDirty;
        if (preset is not null && _savedPresetSnapshots.TryGetValue(preset, out var saved))
        {
            // The library may have been saved from the other side in the meantime.
            var matchesSaved = EditorCurveMatches(side.Content, saved);
            hasEdits = !matchesSaved && (hasEdits || !libraryDirty);
            libraryDirty = !matchesSaved;
        }
        else if (preset is null && side.LibraryPreset is not null)
        {
            // Its preset was deleted, so this is the only copy.
            hasEdits = libraryDirty = true;
        }

        var stillInSync = side.SyncState == DeviceSyncState.InSync && !deviceTouched
            && side.SlotId == EditorSession.TargetSlotId;
        EditorSession.RestoreSide(hasEdits, libraryDirty, stillInSync);
        IsProfileLibraryDirty = _savedPresetSnapshots.Count != Presets.Count
            || Presets.Any(candidate => !_savedPresetSnapshots.TryGetValue(candidate, out var snapshot)
                                        || !PresetMatchesSnapshot(candidate, snapshot))
            || (SelectedPreset is not null && !ReferenceEquals(SelectedPreset, _savedSelectedPreset));
    }

    private void OnCompareSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IsDeviceBusy):
            case nameof(IsDeviceConnected):
                _compareDeviceTouched = true;
                break;
            // Raised for every band, preamp and preset change.
            case nameof(CompareDeltaHint):
            case nameof(SelectedPreset):
            case nameof(SelectedDeviceProfile):
            case nameof(IsSystemEqSelected):
            case nameof(SystemEqState):
            case nameof(SystemEqBypassed):
                RaiseCompareProperties();
                break;
        }
    }

    private void RaiseCompareProperties()
    {
        OnPropertyChanged(nameof(HasComparePreset));
        OnPropertyChanged(nameof(IsCompareAActive));
        OnPropertyChanged(nameof(IsCompareBActive));
        OnPropertyChanged(nameof(CompareStatus));
        OnPropertyChanged(nameof(CompareSwitchName));
        OnPropertyChanged(nameof(CanMatchCompareVolume));
        OnPropertyChanged(nameof(MatchCompareVolume));
        OnPropertyChanged(nameof(MatchVolumeText));
        OnPropertyChanged(nameof(ShowCompareMatchNote));
    }

    /// <summary>What Equalizer APO should play: the snapshot itself, or a quieter copy when it is the louder side.</summary>
    private EqPreset ApplyVolumeMatch(EqPreset snapshot)
    {
        var reduction = MatchCompareVolume ? LimitVolumeReduction(CompareLoudnessDifferenceDb, snapshot.PreampDb) : 0;
        if (reduction <= 0)
        {
            return snapshot;
        }

        _volumeMatchedOriginal = snapshot;
        var quieter = ClonePreset(snapshot);
        quieter.PreampDb = Math.Round(snapshot.PreampDb - reduction, 1);
        return quieter;
    }

    /// <summary>
    /// Equalizer APO keeps playing its file after WolfEQ closes, so put the real preamp back first.
    /// After a crash the next start does this, because only the real curve is remembered.
    /// </summary>
    internal void RestoreVolumeBeforeExit()
    {
        if (_volumeMatchedOriginal is not { } original || !IsSystemEqSelected)
        {
            return;
        }

        _systemEqApplyTimer.Stop();
        _systemEqApplyPending = false;
        var guids = SelectedSystemEqEndpointGuids();
        var bypassed = SystemEqBypassed;
        try
        {
            Task.Run(() => _systemEq.Backend.ApplyAsync(original, guids, bypassed)).Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex)
        {
            AddLog($"The volume match could not be undone: {ex.InnerException?.Message}");
        }
    }
}
