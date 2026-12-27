using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using WolfEQ.Models;
using WolfEQ.Services;

namespace WolfEQ.ViewModels;

/// <summary>
/// The optional "Needed to reach target" line behind the EQ curve. Display only: it never touches bands,
/// the preamp, saved presets or a device, and it is off until you turn it on. Left on, it follows you to the next headphone.
/// </summary>
public sealed partial class MainViewModel
{
    private string? _targetCurvePath;
    private ObservableCollection<EqBand>? _targetCurveBands;
    private bool _readbackKeepsTargetCurve;
    private bool _isTargetCurveShown;
    private TargetCurve? _targetCurve;
    private bool _keepTargetCurveOn;
    private readonly Dictionary<string, TargetCurve> _targetCurveCache = new(StringComparer.Ordinal);
    private CancellationTokenSource? _targetCurveCts;

    /// <summary>Replaced in tests, so none of them goes online.</summary>
    internal Func<string, CancellationToken, Task<TargetCurve>> TargetCurveDownload { get; set; } = null!;
    internal Task TargetCurveLoad { get; private set; } = Task.CompletedTask;

    /// <summary>True when the open preset came from an AutoEq measurement.</summary>
    public bool CanShowTargetCurve => _targetCurvePath is not null;

    /// <summary>The curve to draw, or null while hidden or still downloading.</summary>
    public TargetCurve? TargetCurve
    {
        get => _targetCurve;
        private set
        {
            if (!SetField(ref _targetCurve, value)) return;
            OnPropertyChanged(nameof(CanMatchTarget));
            MatchTargetCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsTargetCurveShown
    {
        get => _isTargetCurveShown;
        set
        {
            if (!CanShowTargetCurve) value = false;
            else _keepTargetCurveOn = value;
            ShowTargetCurve(value);
        }
    }

    private void ShowTargetCurve(bool value)
    {
        if (!SetField(ref _isTargetCurveShown, value, nameof(IsTargetCurveShown))) return;
        if (value) TargetCurveLoad = LoadTargetCurveAsync(_targetCurvePath!);
        else StopTargetCurve();
    }

    private void InitializeTargetCurve()
    {
        TargetCurveDownload = _githubProfileService.DownloadTargetCurveAsync;
        _targetCurvePath = AutoEqGitHubProfileService.FindMeasurementPath(SelectedPreset);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedPreset))
            {
                if (SelectedPreset is { } preset) SetTargetCurvePath(AutoEqGitHubProfileService.FindMeasurementPath(preset));
                else if (_readbackKeepsTargetCurve) _targetCurveBands = Bands;
                else SetTargetCurvePath(null);
                _readbackKeepsTargetCurve = false;
            }
            else if (e.PropertyName == nameof(Bands) && SelectedPreset is null && !ReferenceEquals(Bands, _targetCurveBands))
            {
                SetTargetCurvePath(null);
            }
        };
    }

    /// <summary>
    /// Call before device content replaces the editor. Every write is read back, and that must not hide the line;
    /// a slot with other content may belong to another headphone, so it does.
    /// </summary>
    private void CheckTargetCurveBeforeReadback(K13EqReadback snapshot)
    {
        var editor = Bands.OrderBy(band => band.Number).ToArray();
        // Q is left out because devices round it. A flat slot says nothing about which headphone it is for.
        _readbackKeepsTargetCurve = snapshot.Bands.Any(band => Math.Abs(band.GainDb) >= 0.05)
            && snapshot.Bands.OrderBy(band => band.Number).Select((band, index) => (band, index)).All(item =>
            {
                var gain = item.index < editor.Length && editor[item.index].Enabled ? editor[item.index].GainDb : 0;
                return Math.Abs(item.band.GainDb - gain) < 0.11
                    && (gain == 0 || editor[item.index].FrequencyHz == item.band.FrequencyHz);
            });
        if (!_readbackKeepsTargetCurve) SetTargetCurvePath(null);
    }

    private void SetTargetCurvePath(string? path)
    {
        if (_targetCurvePath == path) return;
        ShowTargetCurve(false);
        _targetCurvePath = path;
        OnPropertyChanged(nameof(CanShowTargetCurve));
        // Left on, it follows you to the next headphone that has a measurement.
        if (path is not null && _keepTargetCurveOn) ShowTargetCurve(true);
    }

    private void StopTargetCurve()
    {
        _targetCurveCts?.Cancel();
        _targetCurveCts = null;
        TargetCurve = null;
    }

    private async Task LoadTargetCurveAsync(string path)
    {
        using var cts = new CancellationTokenSource();
        _targetCurveCts = cts;
        string? problem = null;
        try
        {
            if (!_targetCurveCache.TryGetValue(path, out var curve))
            {
                Status = "Downloading the headphone measurement from AutoEq...";
                curve = await TargetCurveDownload(path, cts.Token);
                if (cts.IsCancellationRequested) return;
                RememberTargetCurve(path, curve);
            }

            TargetCurve = curve;
            var parts = path.Split('\\');
            Status = $"Showing the EQ {parts[^1]} needs to reach its target. Measured by {parts[0]}, from AutoEq.";
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            problem = "AutoEq has no measurement for this headphone, so there is no target line to show.";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.IO.IOException)
        {
            problem = "Couldn't download the measurement. Check your internet connection and try again.";
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            problem = $"Couldn't show the target line. {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_targetCurveCts, cts)) _targetCurveCts = null;
        }

        if (problem is not null)
        {
            ShowTargetCurve(false);
            Status = problem;
        }

        AddLog(Status);
    }
}
