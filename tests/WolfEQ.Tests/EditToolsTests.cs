using WolfEQ.Models;
using WolfEQ.ViewModels;
using Xunit;

namespace WolfEQ.Tests;

public sealed class EditToolsTests
{
    private static (MainViewModel Model, EqPreset Preset) Open(params EqBand[] bands)
    {
        var model = new MainViewModel();
        var preset = new EqPreset { Name = "Mine", PreampDb = -1, Bands = new(bands) };
        model.Presets.Add(preset);
        model.SelectedPreset = preset;
        return (model, preset);
    }

    private static EqBand Band(int number, int frequency, double gain, double q = 1, bool enabled = true)
        => new() { Number = number, FilterType = EqFilterType.Peak, FrequencyHz = frequency, GainDb = gain, Q = q, Enabled = enabled };

    [Fact]
    public void ToneTweaksEditInPlace_WithOneUndo_AndAddNothingToTheLibrary()
    {
        var (model, preset) = Open(Band(1, 50, 1), Band(2, 3000, 0), Band(3, 6000, 4));
        var count = model.Presets.Count;

        model.AddBassCommand.Execute(null);

        Assert.Equal(count, model.Presets.Count);
        Assert.Same(preset, model.SelectedPreset);
        Assert.Equal(3, model.Bands[0].GainDb);
        Assert.Equal(4, model.Bands[2].GainDb);
        Assert.True(model.PreampDb + model.PeakBoostDb <= 0.05);
        Assert.Contains("Undo", model.ToolNote);

        model.UndoCommand.Execute(null);
        Assert.Equal(1, model.Bands[0].GainDb);
        Assert.Equal(-1, model.PreampDb);
    }

    [Fact]
    public void ToneTweaks_LeaveATurnedOffBandWithAGainAlone()
    {
        var (model, _) = Open(Band(1, 50, 9, enabled: false), Band(2, 60, 0, enabled: false));
        model.AddBassCommand.Execute(null);
        Assert.False(model.Bands[0].Enabled);
        Assert.Equal(9, model.Bands[0].GainDb);
        Assert.True(model.Bands[1].Enabled);
        Assert.Equal(2, model.Bands[1].GainDb);
    }

    [Fact]
    public void ToolsSayWhenThereIsNothingToDo_AndLeaveNoUndoStep()
    {
        var (model, _) = Open(Band(1, 1000, 2));
        foreach (var command in new[] { model.AddBassCommand, model.SortBandsByFrequencyCommand, model.EnableAllBandsCommand, model.SmoothBandsCommand })
        {
            // The preamp is part of what Smooth and the tweaks keep safe, so start from a safe one.
            model.PreampDb = -6;
            command.Execute(null);
            Assert.DoesNotContain("Undo", model.ToolNote);
            Assert.Equal(2, model.Bands[0].GainDb);
        }
    }

    [Fact]
    public void BandToolsUndoInOneStep()
    {
        var (model, _) = Open(Band(1, 5000, 12, 9), Band(2, 100, -2), Band(3, 900, 3, enabled: false));

        model.SortBandsByFrequencyCommand.Execute(null);
        Assert.Equal([100, 900, 5000], model.Bands.Select(band => band.FrequencyHz));
        Assert.Equal([1, 2, 3], model.Bands.Select(band => band.Number));
        model.UndoCommand.Execute(null);
        Assert.Equal([5000, 100, 900], model.Bands.Select(band => band.FrequencyHz));

        model.SmoothBandsCommand.Execute(null);
        Assert.Equal((8.0, 4.0), (model.Bands[0].GainDb, model.Bands[0].Q));
        model.UndoCommand.Execute(null);

        model.BypassAllBandsCommand.Execute(null);
        Assert.All(model.Bands, band => Assert.False(band.Enabled));
        model.UndoCommand.Execute(null);
        Assert.Equal([true, true, false], model.Bands.Select(band => band.Enabled));

        model.ZeroAllGainsCommand.Execute(null);
        Assert.All(model.Bands, band => Assert.Equal(0, band.GainDb));
        Assert.Equal(0, model.PreampDb);
        model.UndoCommand.Execute(null);
        Assert.Equal(12, model.Bands[0].GainDb);
        Assert.Equal(-1, model.PreampDb);
    }
}
