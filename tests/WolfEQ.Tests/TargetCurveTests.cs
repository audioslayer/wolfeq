using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Reflection;
using WolfEQ.Models;
using WolfEQ.Services;
using WolfEQ.ViewModels;
using Xunit;

namespace WolfEQ.Tests;

public sealed class TargetCurveTests
{
    private const string Header = "frequency,raw,smoothed,error,error_smoothed,equalization,parametric_eq,fixed_band_eq,equalized_raw,equalized_smoothed,target";

    /// <summary>Same columns as AutoEq. needed(f) = target - smoothed; the raw column is wrong on purpose.</summary>
    internal static string Csv(Func<double, double> needed, Func<double, double> preset, string header = Header)
        => header + "\n" + string.Join("\n", Enumerable.Range(0, 200).Select(i =>
        {
            var f = 20 * Math.Pow(1000, i / 199.0);
            return string.Create(CultureInfo.InvariantCulture, $"{f:0.00},99,{-needed(f):0.000},0,0,0,{preset(f):0.000},0,0,0,0");
        }));

    private static EqPreset AutoEqPreset(string path, string name = "AutoEq - Test", double gain = 3) => new()
    {
        Name = name,
        SourceName = "AutoEq / oratory1990",
        Description = $"Downloaded from an online AutoEq source. Source path: {path}. Imported offline; no device writes were sent.",
        PreampDb = -3,
        Bands = [new() { Number = 1, FrequencyHz = 100, GainDb = gain, Q = 1 }, new() { Number = 2, FrequencyHz = 3000, GainDb = -2, Q = 1 }]
    };

    [Fact]
    public void NeededCurve_IsTargetMinusMeasurement_AlignedToTheMatchingPreset()
    {
        // The headphone really needs -3 dB through the mids; a constant 5 dB on top is only loudness.
        double Needed(double f) => f < 200 ? 4 : -3;
        var curve = TargetCurve.ParseAutoEqCsv("\uFEFF" + Csv(f => Needed(f) + 5, Needed));

        Assert.Equal(4, curve.GainDb(50), 2);
        Assert.Equal(-3, curve.GainDb(1000), 2);
        Assert.Equal(-3, curve.GainDb(40000), 2);
    }

    [Fact]
    public void Parse_DoesNotDependOnThePcCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(1.5, TargetCurve.ParseAutoEqCsv(Csv(_ => 1.5, _ => 1.5)).GainDb(1000), 2);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Parse_SkipsBadRowsAndRejectsUnusableFiles()
    {
        var good = Csv(_ => 2, _ => 2);
        Assert.Equal(2, TargetCurve.ParseAutoEqCsv(good + "\n10,0,0\nNaN,0,NaN,0,0,0,0,0,0,0,0\n\nhello").GainDb(15000), 2);
        Assert.Throws<FormatException>(() => TargetCurve.ParseAutoEqCsv(""));
        Assert.Throws<FormatException>(() => TargetCurve.ParseAutoEqCsv("<html>nope</html>"));
        Assert.Throws<FormatException>(() => TargetCurve.ParseAutoEqCsv(Csv(_ => 2, _ => 2, Header.Replace("target", "other"))));
        Assert.Throws<FormatException>(() => TargetCurve.ParseAutoEqCsv(string.Join('\n', good.Split('\n').Take(10))));
    }

    [Theory]
    [InlineData(@"oratory1990\over-ear\Sennheiser HD 650", true)]
    [InlineData(@"crinacle\711 in-ear\Moondrop Chu 2", false)]
    [InlineData(@"oratory1990\..\..\secret", false)]
    [InlineData("nothing", false)]
    public void OnlyAutoEqPresetsWithAPublishedMeasurementQualify(string path, bool expected)
        => Assert.Equal(expected, AutoEqGitHubProfileService.FindMeasurementPath(AutoEqPreset(path)) == path);

    [Fact]
    public void OpraAndOwnPresetsDoNotQualify_AndUrlsStayInsideTheRepository()
    {
        Assert.Null(AutoEqGitHubProfileService.FindMeasurementPath(null));
        Assert.Null(AutoEqGitHubProfileService.FindMeasurementPath(new EqPreset { SourceName = "OPRA / oratory1990", Description = "Downloaded from OPRA" }));
        Assert.Null(AutoEqGitHubProfileService.FindMeasurementPath(EqPreset.AnandaHarmanStarter()));
        Assert.Equal("https://raw.githubusercontent.com/jaakkopasanen/AutoEq/master/results/Super%20Review/in-ear/A%20%2B%20B%3F%23/A%20%2B%20B%3F%23.csv",
            AutoEqGitHubProfileService.BuildMeasurementUrl(@"Super Review\in-ear\A + B?#"));
    }

    [Fact]
    public async Task ShowingTheCurve_ChangesNothingElse_AndItFollowsToTheNextHeadphone()
    {
        var (model, first) = Open(@"lab\over-ear\One");
        var before = Snapshot(model);
        Assert.True(model.CanShowTargetCurve);
        Assert.False(model.IsTargetCurveShown);
        Assert.Null(model.TargetCurve);

        model.IsTargetCurveShown = true;
        await model.TargetCurveLoad;
        Assert.NotNull(model.TargetCurve);
        Assert.Equal(before, Snapshot(model));
        Assert.False(model.CanUndo);

        // A renamed or re-saved copy of the same headphone keeps it.
        Select(model, AutoEqPreset(@"lab\over-ear\One", "Copy"));
        Assert.NotNull(model.TargetCurve);

        Select(model, AutoEqPreset(@"lab\over-ear\Two", "Two"));
        Assert.True(model.CanShowTargetCurve);
        Assert.True(model.IsTargetCurveShown); // Left on, it follows to the next headphone.
        await model.TargetCurveLoad;
        Assert.NotNull(model.TargetCurve);

        Select(model, EqPreset.AnandaMusic());
        Assert.False(model.CanShowTargetCurve);
        model.IsTargetCurveShown = true;
        Assert.False(model.IsTargetCurveShown);
        Assert.Equal(3, first.Bands[0].GainDb);
    }

    [Fact]
    public async Task HidingOrSwitchingWhileDownloading_NeverShowsALateCurve()
    {
        var (model, _) = Open(@"lab\over-ear\One");
        var pending = new TaskCompletionSource<TargetCurve>();
        CancellationToken seen = default;
        model.TargetCurveDownload = (_, token) => { seen = token; return pending.Task; };

        model.IsTargetCurveShown = true;
        var load = model.TargetCurveLoad;
        var asked = 0;
        var next = new TaskCompletionSource<TargetCurve>();
        model.TargetCurveDownload = (_, _) => { asked++; return next.Task; };
        Select(model, AutoEqPreset(@"lab\over-ear\Two", "Two"));
        Assert.True(seen.IsCancellationRequested);
        pending.SetResult(TargetCurve.ParseAutoEqCsv(Csv(_ => 1, _ => 1)));
        await load;

        Assert.Null(model.TargetCurve);
        Assert.Equal(1, asked);
        model.IsTargetCurveShown = false;
        next.SetResult(TargetCurve.ParseAutoEqCsv(Csv(_ => 1, _ => 1)));
        await model.TargetCurveLoad;
        Assert.Null(model.TargetCurve);
    }

    [Fact]
    public async Task FailedDownload_TurnsItselfOffAndSaysWhy()
    {
        var (model, _) = Open(@"lab\over-ear\One");
        model.TargetCurveDownload = (_, _) => Task.FromException<TargetCurve>(new HttpRequestException("x", null, HttpStatusCode.NotFound));
        model.IsTargetCurveShown = true;
        await model.TargetCurveLoad;
        Assert.False(model.IsTargetCurveShown);
        Assert.Contains("no measurement", model.Status);

        model.TargetCurveDownload = (_, _) => Task.FromException<TargetCurve>(new TaskCanceledException("timeout"));
        model.IsTargetCurveShown = true;
        await model.TargetCurveLoad;
        Assert.False(model.IsTargetCurveShown);
        Assert.Contains("try again", model.Status);
    }

    [Fact]
    public async Task ReadingBackTheSameEqKeepsTheCurve_AnotherSlotClearsIt()
    {
        var (model, _) = Open(@"lab\over-ear\One");
        model.IsTargetCurveShown = true;
        await model.TargetCurveLoad;

        ReadBack(model, 3);
        Assert.Null(model.SelectedPreset);
        Assert.NotNull(model.TargetCurve);
        model.Bands[0].GainDb = 5;
        ReadBack(model, 5);
        Assert.NotNull(model.TargetCurve);

        ReadBack(model, -4);
        Assert.Null(model.TargetCurve);
        Assert.False(model.CanShowTargetCurve);
    }

    private static void ReadBack(MainViewModel model, double firstGain)
        => typeof(MainViewModel).GetMethod("ApplySnapshotToEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model,
            [new K13EqReadback(null!, model.SelectedDeviceProfile, 0, null, -3, true,
                [new K13EqBandReadback(1, 100, firstGain, 1.02, 0), new K13EqBandReadback(2, 3000, -2, 1, 0)], [])]);

    private static (MainViewModel Model, EqPreset Preset) Open(string path)
    {
        var model = new MainViewModel
        {
            TargetCurveDownload = (_, _) => Task.FromResult(TargetCurve.ParseAutoEqCsv(Csv(_ => 1, _ => 1)))
        };
        var preset = AutoEqPreset(path);
        Select(model, preset);
        return (model, preset);
    }

    private static void Select(MainViewModel model, EqPreset preset)
    {
        model.Presets.Add(preset);
        model.SelectedPreset = preset;
    }

    private static string Snapshot(MainViewModel model)
        => $"{model.PreampDb}|{model.IsProfileLibraryDirty}|{model.EditorSession.WouldReplaceUnsavedEdits}|{model.SelectedPreset?.Description}|"
           + string.Join(",", model.Bands.Select(b => $"{b.FrequencyHz}/{b.GainDb}/{b.Q}/{b.Enabled}"));
}
