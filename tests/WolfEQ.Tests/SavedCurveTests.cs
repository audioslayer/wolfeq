using WolfEQ.Models;
using WolfEQ.Services;
using WolfEQ.ViewModels;
using Xunit;

namespace WolfEQ.Tests;

public sealed class SavedCurveTests : IDisposable
{
    private readonly SystemEqTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    /// <summary>"Other" and "Mine" are saved; "Mine" (gain 1, preamp -3) is open with unsaved edits.</summary>
    private MainViewModel EditedMine()
    {
        var model = _rig.CreateModel();
        foreach (var preset in new[] { SystemEqTestRig.Preset("Other", 2, -2), SystemEqTestRig.Preset("Mine", 1, -3) })
        {
            model.Presets.Add(preset);
            model.LibrarySelection = preset;
            Assert.True(model.TryOpenLibrarySelection());
        }

        Assert.True(model.TrySaveNamedLibraryPreset("Mine", out _));
        model.Bands[0].GainDb = 5;
        model.PreampDb = -7;
        return model;
    }

    private EqPreset OnDisk(string name) => new LocalPresetLibraryService(_rig.LibraryPath).Load().Single(preset => preset.Name == name);

    private static void AssertCurve(EqPreset preset, double gain, double preamp)
        => Assert.Equal((gain, preamp), (preset.Bands[0].GainDb, preset.PreampDb));

    [Fact]
    public void SavingUnderANewNameLeavesTheOriginalAlone()
    {
        var model = EditedMine();

        Assert.True(model.TrySaveNamedLibraryPreset("Mine 2", out _));

        AssertCurve(OnDisk("Mine"), 1, -3);
        AssertCurve(OnDisk("Mine 2"), 5, -7);
        AssertCurve(model.Presets.Single(preset => preset.Name == "Mine"), 1, -3);
        Assert.Equal("Mine 2", model.SelectedPreset!.Name);
        Assert.Equal(5, model.Bands[0].GainDb);
        Assert.False(model.HasUnsavedTrayEdits);
        // A later save must not bring the edits back.
        model.SaveToLibraryCommand.Execute(null);
        AssertCurve(OnDisk("Mine"), 1, -3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DiscardedEditsStayDiscarded(bool viaLibraryList)
    {
        var model = EditedMine();
        model.ConfirmDialog = (_, _) => true;
        var other = model.Presets.Single(preset => preset.Name == "Other");
        if (viaLibraryList) model.SelectedPreset = other;
        else
        {
            model.LibrarySelection = other;
            Assert.True(model.TryOpenLibrarySelection());
        }

        model.SaveToLibraryCommand.Execute(null);

        AssertCurve(OnDisk("Mine"), 1, -3);
        AssertCurve(OnDisk("Other"), 2, -2);
        AssertCurve(model.Presets.Single(preset => preset.Name == "Mine"), 1, -3);
    }

    [Fact]
    public void KeepingTheEditsKeepsThem()
    {
        var model = EditedMine();
        model.ConfirmDialog = (_, _) => false;
        model.LibrarySelection = model.Presets.Single(preset => preset.Name == "Other");
        Assert.False(model.TryOpenLibrarySelection());

        model.SaveToLibraryCommand.Execute(null);

        AssertCurve(OnDisk("Mine"), 5, -7);
    }
}
