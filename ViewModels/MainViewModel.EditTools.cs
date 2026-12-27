using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using WolfEQ.Models;
using WolfEQ.Services;

namespace WolfEQ.ViewModels;

/// <summary>
/// The tool row under the curve. Every tool changes the open EQ in one undoable step, like dragging a point, and
/// says what it did next to the preamp. None of them adds presets to the Library.
/// </summary>
public sealed partial class MainViewModel
{
    private DispatcherTimer? _toolNoteTimer;
    private string? _toolNote;

    /// <summary>What the last tool did. Clears itself after a few seconds.</summary>
    public string? ToolNote
    {
        get => _toolNote;
        private set => SetField(ref _toolNote, value);
    }

    private void ShowToolNote(string note)
    {
        Status = note;
        AddLog(note);
        ToolNote = note;
        if (_toolNoteTimer is null)
        {
            _toolNoteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _toolNoteTimer.Tick += (_, _) => { _toolNoteTimer.Stop(); ToolNote = null; };
        }
        _toolNoteTimer.Stop();
        _toolNoteTimer.Start();
    }

    private void EditInPlace(IEnumerable<EqBand> changed, double preampDb, string done, string nothingToDo)
    {
        if (Bands.Count == 0) return;
        CommitEditHistoryNow();
        var edited = new EqPreset { PreampDb = preampDb, Bands = new ObservableCollection<EqBand>(changed) };
        if (EditorCurveMatches(edited, BuildEditorPresetSnapshot()))
        {
            ShowToolNote(nothingToDo);
            return;
        }

        RestoreEditorHistorySnapshot(edited);
        CommitPendingEditHistory();
        ShowToolNote($"{done} Undo takes it back.");
    }

    private IEnumerable<EqBand> EditedBands(Action<EqBand> change) => Bands.Select(band =>
    {
        var copy = band.Clone();
        change(copy);
        return copy;
    });

    /// <summary>The preamp lowered, if needed, so the new boosts can't clip. Never raised.</summary>
    private double PreampFor(IReadOnlyCollection<EqBand> bands)
        => Math.Max(SelectedDeviceProfile.MinPreampDb, Math.Round(Math.Min(PreampDb, -EqResponse.PeakDb(bands)), 1));

    private void EnableAllBands()
        => EditInPlace(EditedBands(band => band.Enabled = true), PreampDb, "All bands are on.", "All bands are already on.");

    private void BypassAllBands()
        => EditInPlace(EditedBands(band => band.Enabled = false), PreampDb, "All bands are off.", "All bands are already off.");

    private void ZeroAllGains()
        => EditInPlace(EditedBands(band => band.GainDb = 0), 0, "All gains and the preamp are at 0 dB.", "It is already flat.");

    private void SortBandsByFrequency() => EditInPlace(
        Bands.OrderBy(band => band.FrequencyHz).Select((band, index) =>
        {
            var copy = band.Clone();
            copy.Number = index + 1;
            return copy;
        }).ToList(), PreampDb, "Bands now run from low to high.", "Bands already run from low to high.");

    private void SmoothBands()
    {
        var bands = EditedBands(band =>
        {
            band.GainDb = Math.Clamp(band.GainDb, -8, 8);
            band.Q = Math.Min(band.Q, 4);
        }).ToList();
        EditInPlace(bands, PreampFor(bands), "Eased the sharpest and strongest bands.", "Nothing here is sharp or strong enough to ease.");
    }

    private void AddBass() => ShapeTone("Added bass.", frequency => frequency switch
    {
        <= 60 => 2.0,
        <= 120 => 1.4,
        <= 220 => 0.6,
        >= 300 and <= 500 => -0.3,
        _ => 0
    });

    private void AddWarmth() => ShapeTone("Made it warmer.", frequency => frequency switch
    {
        <= 90 => 1.6,
        <= 180 => 1.0,
        >= 5500 and <= 9500 => -1.2,
        >= 10000 => -0.7,
        _ => 0
    });

    private void SoftenTreble() => ShapeTone("Softened the treble.", frequency => frequency switch
    {
        >= 2500 and < 5000 => -0.7,
        >= 5000 and < 9000 => -1.8,
        >= 9000 => -1.0,
        _ => 0
    });

    private void AddGamingClarity() => ShapeTone("Brought footsteps and voices forward.", frequency => frequency switch
    {
        <= 90 => -0.8,
        >= 120 and <= 250 => -0.4,
        >= 1800 and <= 3500 => 0.9,
        >= 5000 and <= 8500 => -1.1,
        _ => 0
    });

    private void ShapeTone(string done, Func<int, double> gainChangeAt)
    {
        var profile = SelectedDeviceProfile;
        var bands = EditedBands(band =>
        {
            var change = gainChangeAt(band.FrequencyHz);
            // A band that was turned off with a gain set stays off; turning it on would bring that gain back too.
            if (change == 0 || (!band.Enabled && band.GainDb != 0)) return;
            band.Enabled = true;
            band.GainDb = Math.Clamp(Math.Round(band.GainDb + change, 1), profile.MinGainDb, profile.MaxGainDb);
        }).ToList();
        EditInPlace(bands, PreampFor(bands), done, "None of your bands can change that. Move one into that range first.");
    }

    private void CopyText(string text, string done)
    {
        try
        {
            Clipboard.SetText(text);
            ShowToolNote(done);
        }
        catch (ExternalException)
        {
            ShowToolNote("Couldn't copy. Another app is using the clipboard. Try again.");
        }
    }
}
