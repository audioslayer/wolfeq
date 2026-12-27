using System.Collections.ObjectModel;
using System.IO;
using WolfEQ.Models;
using WolfEQ.Services;
using Xunit;

namespace WolfEQ.Tests;

public sealed class PresetBandCountTests
{
    [Theory]
    [InlineData(5, 10)]
    [InlineData(10, 10)]
    [InlineData(31, 31)]
    public void LibraryKeepsEveryBandAcrossARestart(int saved, int loaded)
    {
        var path = Path.Combine(Path.GetTempPath(), $"wolfeq-bands-{Guid.NewGuid():N}.json");
        try
        {
            var bands = Enumerable.Range(1, saved).Select(i => new EqBand
            {
                Number = i, Enabled = true, FilterType = EqFilterType.Peak, FrequencyHz = 100 * i, GainDb = i / 10.0, Q = 1.5
            });
            new LocalPresetLibraryService(path).Save([new EqPreset { Name = "Test", Bands = new ObservableCollection<EqBand>(bands) }]);

            var preset = Assert.Single(new LocalPresetLibraryService(path).Load());

            Assert.Equal(loaded, preset.Bands.Count);
            Assert.Equal((saved, 100 * saved, saved / 10.0), (preset.Bands[saved - 1].Number, preset.Bands[saved - 1].FrequencyHz, preset.Bands[saved - 1].GainDb));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
