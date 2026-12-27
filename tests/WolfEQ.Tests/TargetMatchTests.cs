using System.Net.Http;
using System.Reflection;
using WolfEQ.Models;
using WolfEQ.Services;
using WolfEQ.ViewModels;
using Xunit;

namespace WolfEQ.Tests;

public sealed class TargetMatchTests
{
    // Bass rise, upper-mid dip, treble peak and a wild top end: the usual shape of a real measurement.
    private static double Needed(double f)
        => 5 / (1 + Math.Pow(f / 90, 2)) - 3 * Bump(f, 250, 1) - 4 * Bump(f, 3200, 0.5) + 5 * Bump(f, 7000, 0.4) + (f > 12000 ? 12 * Math.Sin(f / 400) : 0);

    private static double Bump(double f, double center, double octaves) => Math.Exp(-Math.Pow(Math.Log2(f / center) / octaves, 2));
    private static TargetCurve Curve(Func<double, double>? needed = null) => TargetCurve.ParseAutoEqCsv(TargetCurveTests.Csv(needed ?? Needed, needed ?? Needed));
    private static TargetMatchLimits Limits(FiioDeviceProfile p) => new(p.BandCount, p.MinGainDb, p.MaxGainDb, p.MinQ, p.MaxQFor, p.SupportsFilter);

    public static TheoryData<string> Devices => new(FiioDeviceProfiles.All.Select(profile => profile.Id));

    [Theory, MemberData(nameof(Devices))]
    public void EveryDeviceGetsAnEqItCanPlayThatIsCloserThanFlat(string id)
    {
        var profile = FiioDeviceProfiles.All.Single(p => p.Id == id);
        var curve = Curve();
        var bands = TargetMatcher.Match(curve, Limits(profile));

        Assert.Equal(Enumerable.Range(1, profile.BandCount), bands.Select(b => b.Number));
        Assert.All(bands, b =>
        {
            Assert.True(profile.SupportsFilter(b.FilterType));
            Assert.InRange(b.GainDb, Math.Max(-12, profile.MinGainDb), Math.Min(TargetMatcher.MaxBoostDb, profile.MaxGainDb));
            Assert.InRange(b.Q, Math.Max(0.4, profile.MinQ), profile.MaxQFor(b.FilterType));
            Assert.True(b.FilterType != EqFilterType.Peak || b.FrequencyHz <= 9000);
        });
        var flat = TargetMatcher.AverageErrorDb(curve, []);
        var error = TargetMatcher.AverageErrorDb(curve, bands);
        Assert.True(error < (profile.BandCount >= 8 ? 0.6 : 1.1), $"{id}: {error:0.00} dB, flat {flat:0.00} dB");
    }

    [Fact]
    public void BoostsStayLimited_AndTheSameTargetAlwaysGivesTheSameEq()
    {
        var curve = Curve(f => f < 100 ? 20 : 0);
        var bands = TargetMatcher.Match(curve, Limits(FiioDeviceProfiles.K13R2R));
        Assert.True(EqResponse.PeakDb(bands) <= TargetMatcher.MaxBoostDb + 1.5, $"{EqResponse.PeakDb(bands)}");
        Assert.Equal(Text(bands), Text(TargetMatcher.Match(curve, Limits(FiioDeviceProfiles.K13R2R))));
    }

    [Fact]
    public async Task Match_IsOneUndoStep_LeavesHeadroom_AndNeedsATarget()
    {
        var model = Model(out _);
        var before = Text(model.Bands);
        var preamp = model.PreampDb;
        Assert.False(model.MatchTargetCommand.CanExecute(null));
        model.IsTargetCurveShown = true;
        await model.TargetCurveLoad;
        Assert.True(model.MatchTargetCommand.CanExecute(null));

        model.MatchTargetCommand.Execute(null);
        Assert.NotEqual(before, Text(model.Bands));
        Assert.True(model.PreampDb + model.PeakBoostDb <= 0.05);
        Assert.True(model.EditorSession.WouldReplaceUnsavedEdits);
        Assert.NotNull(model.TargetCurve);

        model.UndoCommand.Execute(null);
        Assert.Equal(before, Text(model.Bands));
        Assert.Equal(preamp, model.PreampDb);
        Assert.False(model.CanUndo);
    }

    [Fact]
    public async Task LibraryPreview_DownloadsOnlyWhileOpen_AndOncePerHeadphone()
    {
        var model = Model(out var first);
        var asked = new List<string>();
        model.LibraryTargetDelay = TimeSpan.Zero;
        model.TargetCurveDownload = (path, _) => { asked.Add(path); return Task.FromResult(Curve()); };
        var second = Preset("Two");
        model.Presets.Add(second);

        model.LibrarySelection = second;
        model.LibrarySelection = first;
        Assert.Empty(asked);
        model.IsLibraryShown = true;
        await model.LibraryTargetLoad;
        Assert.NotNull(model.LibraryTargetCurve);
        Assert.Null(model.TargetCurve);

        model.LibrarySelection = second;
        await model.LibraryTargetLoad;
        model.LibrarySelection = first;
        Assert.NotNull(model.LibraryTargetCurve);
        Assert.Equal(2, asked.Count);

        model.LibrarySelection = model.Presets.First(p => !p.HasTargetCurve);
        Assert.Null(model.LibraryTargetCurve);
    }

    [Fact]
    public async Task LibraryPreview_OfflineStaysQuiet_AndTriesAgain()
    {
        var model = Model(out var preset);
        model.LibraryTargetDelay = TimeSpan.Zero;
        model.TargetCurveDownload = (_, _) => Task.FromException<TargetCurve>(new HttpRequestException("offline"));
        model.LibrarySelection = preset;
        var status = model.Status;
        model.IsLibraryShown = true;
        await model.LibraryTargetLoad;
        Assert.Null(model.LibraryTargetCurve);
        Assert.Equal(status, model.Status);

        model.TargetCurveDownload = (_, _) => Task.FromResult(Curve());
        model.IsLibraryShown = false;
        model.IsLibraryShown = true;
        await model.LibraryTargetLoad;
        Assert.NotNull(model.LibraryTargetCurve);
    }

    [Fact]
    public void ASlotCanBeNamedWithoutSwitchingToIt()
    {
        var model = Model(out _);
        TextPromptRequest? asked = null;
        model.TextPromptDialog = request => { asked = request; return "  Movies  "; };
        var slot = model.DeviceUserPresets[3];
        var selected = model.SelectedDeviceUserPreset.PresetId;
        var binding = typeof(MainViewModel).GetField("_binding", BindingFlags.Instance | BindingFlags.NonPublic)!;
        binding.SetValue(model, new DeviceBindingSettings());
        Assert.False(model.PromptRenameSlot(slot)); // No saved device yet: names belong to one unit.
        Assert.Null(asked);

        binding.SetValue(model, new DeviceBindingSettings { UsbPath = $"usb-{Guid.NewGuid():N}" });
        Assert.True(model.PromptRenameSlot(slot));
        Assert.Equal("Movies", model.DeviceUserPresets[3].LocalEqName);
        Assert.Equal(selected, model.SelectedDeviceUserPreset.PresetId);
        Assert.NotNull(asked!.Validate!("  "));
        Assert.NotNull(asked.Validate!(new string('x', 41)));

        model.TextPromptDialog = _ => null;
        Assert.False(model.PromptRenameSlot(model.DeviceUserPresets[3]));
        Assert.Equal("Movies", model.DeviceUserPresets[3].LocalEqName);
    }

    private static MainViewModel Model(out EqPreset preset)
    {
        var model = new MainViewModel { TargetCurveDownload = (_, _) => Task.FromResult(Curve()) };
        model.SelectedDeviceProfile = FiioDeviceProfiles.K13R2R;
        preset = Preset("One");
        model.Presets.Add(preset);
        model.SelectedPreset = preset;
        return model;
    }

    private static EqPreset Preset(string name) => new()
    {
        Name = name, SourceName = "AutoEq / lab", PreampDb = -3,
        Description = $@"Downloaded from an online AutoEq source. Source path: lab\over-ear\{name}. Imported offline; no device writes were sent.",
        Bands = [.. Enumerable.Range(1, 10).Select(i => new EqBand { Number = i, FrequencyHz = 100 * i, GainDb = i == 1 ? 3 : 0, Q = 1 })]
    };

    private static string Text(IEnumerable<EqBand> bands) => string.Join(";", bands.Select(b => $"{b.FilterType} {b.FrequencyHz} {b.GainDb} {b.Q}"));
}
