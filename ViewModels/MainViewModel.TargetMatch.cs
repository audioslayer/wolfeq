using System.Collections.ObjectModel;
using WolfEQ.Models;
using WolfEQ.Services;

namespace WolfEQ.ViewModels;

/// <summary>
/// "Match" sets the bands to the target line in one undoable step. The Library preview draws the same line, so a
/// headphone's target is visible before its preset is opened.
/// </summary>
public sealed partial class MainViewModel
{
    private RelayCommand? _matchTargetCommand;
    private bool _isLibraryShown;
    private string? _libraryTargetPath;
    private TargetCurve? _libraryTargetCurve;
    private CancellationTokenSource? _libraryTargetCts;

    /// <summary>Wait before downloading, so moving through the list quickly fetches only where it stops.</summary>
    internal TimeSpan LibraryTargetDelay { get; set; } = TimeSpan.FromMilliseconds(250);
    internal Task LibraryTargetLoad { get; private set; } = Task.CompletedTask;

    public bool CanMatchTarget => TargetCurve is not null;
    public RelayCommand MatchTargetCommand => _matchTargetCommand ??= new RelayCommand(MatchTarget, () => CanMatchTarget);

    private void MatchTarget()
    {
        if (TargetCurve is not { } curve) return;
        CommitEditHistoryNow();
        var profile = SelectedDeviceProfile;
        var bands = TargetMatcher.Match(curve, new TargetMatchLimits(
            IsSystemEqSelected ? Math.Min(Bands.Count, 10) : profile.BandCount,
            profile.MinGainDb, profile.MaxGainDb, profile.MinQ, profile.MaxQFor, profile.SupportsFilter));
        RestoreEditorHistorySnapshot(new EqPreset
        {
            Name = "Matched to target",
            Bands = new ObservableCollection<EqBand>(bands),
            PreampDb = Math.Min(0, -EqResponse.PeakDb(bands))
        });
        CommitPendingEditHistory();
        Status = $"Matched the target with {bands.Count} bands, {TargetMatcher.AverageErrorDb(curve, bands):0.0} dB off on average. Undo brings your EQ back.";
        AddLog(Status);
    }

    /// <summary>Set by the Library panel. Nothing is downloaded for the preview while the Library is closed.</summary>
    public bool IsLibraryShown
    {
        get => _isLibraryShown;
        set { if (SetField(ref _isLibraryShown, value)) RefreshLibraryTargetCurve(); }
    }

    /// <summary>The line behind the Library preview, or null when there is none or it could not be downloaded.</summary>
    public TargetCurve? LibraryTargetCurve
    {
        get => _libraryTargetCurve;
        private set => SetField(ref _libraryTargetCurve, value);
    }

    private void RefreshLibraryTargetCurve()
    {
        var path = IsLibraryShown ? AutoEqGitHubProfileService.FindMeasurementPath(LibraryDetailPreset) : null;
        if (path == _libraryTargetPath) return;
        _libraryTargetPath = path;
        _libraryTargetCts?.Cancel();
        _libraryTargetCts = null;
        LibraryTargetCurve = path is not null && _targetCurveCache.TryGetValue(path, out var known) ? known : null;
        if (path is not null && LibraryTargetCurve is null) LibraryTargetLoad = LoadLibraryTargetCurveAsync(path);
    }

    private async Task LoadLibraryTargetCurveAsync(string path)
    {
        using var cts = new CancellationTokenSource();
        _libraryTargetCts = cts;
        try
        {
            await Task.Delay(LibraryTargetDelay, cts.Token);
            var curve = await TargetCurveDownload(path, cts.Token);
            if (cts.IsCancellationRequested) return;
            RememberTargetCurve(path, curve);
            LibraryTargetCurve = curve;
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or System.IO.IOException
                                       or FormatException or InvalidOperationException)
        {
            // The preview is still useful without the line, so this only goes to the log.
            AddLog($"No target line for the Library preview: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_libraryTargetCts, cts))
            {
                _libraryTargetCts = null;
                if (LibraryTargetCurve is null) _libraryTargetPath = null; // Try again next time it is selected.
            }
        }
    }

    private void RememberTargetCurve(string path, TargetCurve curve)
    {
        if (_targetCurveCache.Count >= 50) _targetCurveCache.Clear();
        _targetCurveCache[path] = curve;
    }
}
