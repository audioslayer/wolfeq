using WolfEQ.Models;
using WolfEQ.Services;
using Xunit;

namespace WolfEQ.Tests;

public sealed class EqResponseTests
{
    private static EqBand Band(int hz, double gain, double q = 1, EqFilterType type = EqFilterType.Peak, bool enabled = true)
        => new() { FrequencyHz = hz, GainDb = gain, Q = q, FilterType = type, Enabled = enabled };

    [Fact]
    public void OverlappingBoostsAddUp()
        => Assert.Equal(10, EqResponse.PeakDb([Band(100, 6), Band(100, 4)]));

    [Theory]
    [InlineData(1000, 10)]
    [InlineData(1013, 10)]
    [InlineData(8, 0.1)]
    [InlineData(20000, 3)]
    public void NarrowSingleBoostKeepsItsOwnGain(int hz, double q)
        => Assert.Equal(6, EqResponse.PeakDb([Band(hz, 6, q)]), 1);

    [Fact]
    public void PeakNeverUnderstatesTheCurve()
    {
        EqBand[] bands = [Band(31, 8.2, 0.7), Band(62, 6, 0.9), Band(95, 5, 1.4), Band(40, 4, 0.71, EqFilterType.LowShelf)];
        var peak = EqResponse.PeakDb(bands);
        Assert.True(peak > 8.2 + 3);
        for (var hz = 20; hz < 20000; hz++)
        {
            Assert.True(EqResponse.GainDb(hz, bands) <= peak + 0.02);
        }
    }

    [Fact]
    public void FlatDisabledAndEmptyAreZero()
    {
        Assert.Equal(0, EqResponse.PeakDb([]));
        Assert.Equal(0, EqResponse.PeakDb([Band(100, 0), Band(100, 9, enabled: false)]));
        Assert.Equal(0, EqResponse.LoudnessDb([], 0), 6);
    }

    [Fact]
    public void ResonantPassFilterCanPeakWithoutGain()
        => Assert.True(EqResponse.PeakDb([Band(1000, 0, 4, EqFilterType.LowPass)]) > 11);

    [Fact]
    public void LoudnessFollowsPreampAndWeighsTheMidsAboveDeepBass()
    {
        Assert.Equal(-6, EqResponse.LoudnessDb([], -6), 6);
        var mids = EqResponse.LoudnessDb([Band(2000, 6)], 0);
        var deepBass = EqResponse.LoudnessDb([Band(25, 6)], 0);
        Assert.InRange(mids, 1, 6);
        Assert.InRange(deepBass, 0, mids / 2);
    }
}
