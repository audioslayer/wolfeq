using WolfEQ.Models;

namespace WolfEQ.ViewModels;

/// <summary>
/// Editing changes the library preset itself. When edits are discarded, saved under another name or held by the
/// other A/B side, the preset has to go back to its saved curve, or the next save of any preset would save them too.
/// </summary>
public sealed partial class MainViewModel
{
    // The user agreed to lose this preset's edits; they go once something else is really in the editor.
    private EqPreset? _editsDiscardedFrom;

    private void RestoreDiscardedEdits()
    {
        if (_editsDiscardedFrom is { } preset && !ReferenceEquals(preset, SelectedPreset))
        {
            RestoreSavedCurve(preset);
        }

        _editsDiscardedFrom = null;
    }

    /// <summary>Only call for a preset that is no longer in the editor. Never-saved presets stay as they are.</summary>
    private void RestoreSavedCurve(EqPreset preset)
    {
        if (_savedPresetSnapshots.TryGetValue(preset, out var saved) && !EditorCurveMatches(preset, saved))
        {
            CopyCurve(saved, preset);
        }
    }

    private EqPreset SavedVersionOf(EqPreset preset)
    {
        var copy = ClonePreset(preset);
        if (_savedPresetSnapshots.TryGetValue(preset, out var saved))
        {
            CopyCurve(saved, copy);
        }

        return copy;
    }

    private static void CopyCurve(EqPreset from, EqPreset to)
    {
        to.PreampDb = from.PreampDb;
        to.Bands.Clear();
        foreach (var band in from.Bands)
        {
            to.Bands.Add(band.Clone());
        }
    }
}
