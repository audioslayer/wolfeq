using WolfEQ.Models;

namespace WolfEQ.Services;

/// <summary>
/// The combined frequency response of a set of bands, as the DACs and Equalizer APO play it (RBJ filters, Q-form
/// shelves). The graph, the clipping check and loudness matching all use this, so they always agree. Pure: no I/O.
/// </summary>
public static class EqResponse
{
    private const double SampleRate = 48000.0;
    private const double MinHz = 20.0;
    private const double MaxHz = 20000.0;
    private const int GridPoints = 360; // about 1/36 octave
    private static readonly ResponsePoint[] Grid = Enumerable.Range(0, GridPoints)
        .Select(index => ResponsePoint.At(MinHz * Math.Pow(MaxHz / MinHz, index / (GridPoints - 1.0))))
        .ToArray();

    // ITU-R BS.1770 K-weighting: a high shelf for the head and a high pass for low bass.
    private static readonly double[] LoudnessWeights = Grid
        .Select(point => Design(EqFilterType.HighShelf, 1681.97, 3.99984, 0.7071752).Power(point)
                         * Design(EqFilterType.HighPass, 38.135, 0, 0.5003).Power(point))
        .ToArray();

    /// <summary>Gain of one band in dB, ignoring whether it is enabled.</summary>
    public static double BandGainDb(double frequencyHz, EqBand band, double? gainOverrideDb = null)
        => ToDb(Design(band, gainOverrideDb).Power(ResponsePoint.At(frequencyHz)));

    /// <summary>Gain of all enabled bands together in dB, without the preamp.</summary>
    public static double GainDb(double frequencyHz, IEnumerable<EqBand> bands)
    {
        var point = ResponsePoint.At(frequencyHz);
        return bands.Where(band => band.Enabled).Sum(band => ToDb(Design(band).Power(point)));
    }

    /// <summary>
    /// Highest point of the combined curve from 20 Hz to 20 kHz, without the preamp, rounded up to 0.1 dB.
    /// Overlapping boosts add up, so this can be well above the largest single band. Negative when everything is cut.
    /// </summary>
    public static double PeakDb(IEnumerable<EqBand> bands)
    {
        var enabled = bands.Where(band => band.Enabled).ToArray();
        if (enabled.Length == 0)
        {
            return 0;
        }

        var filters = enabled.Select(band => Design(band)).ToArray();
        // Narrow peaks can fall between grid points, so also look at each band's own frequency.
        var peak = Grid.Concat(enabled.Select(band => ResponsePoint.At(band.FrequencyHz)))
            .Max(point => TotalPower(filters, point));
        return Math.Ceiling(ToDb(peak) * 10 - 0.1) / 10 + 0.0;
    }

    /// <summary>
    /// How much louder (+) or quieter (-) the bands and preamp make music, in dB. Uses pink noise, which has roughly
    /// the balance of music, with K-weighting. Compare two of these to match the volume of two EQs.
    /// </summary>
    public static double LoudnessDb(IEnumerable<EqBand> bands, double preampDb)
    {
        var filters = bands.Where(band => band.Enabled).Select(band => Design(band)).ToArray();
        double shaped = 0, flat = 0;
        for (var index = 0; index < Grid.Length; index++)
        {
            shaped += LoudnessWeights[index] * TotalPower(filters, Grid[index]);
            flat += LoudnessWeights[index];
        }

        return ToDb(shaped / flat) + preampDb;
    }

    private static double TotalPower(Biquad[] filters, ResponsePoint point)
    {
        var power = 1.0;
        foreach (var filter in filters)
        {
            power *= filter.Power(point);
        }

        return power;
    }

    private static double ToDb(double power) => 10 * Math.Log10(Math.Max(power, 1e-12));

    private static Biquad Design(EqBand band, double? gainOverrideDb = null)
        => Design(band.FilterType, band.FrequencyHz, gainOverrideDb ?? band.GainDb, Math.Clamp(band.Q, 0.1, 10.0));

    private static Biquad Design(EqFilterType type, double frequencyHz, double gainDb, double q)
    {
        var omega = 2 * Math.PI * Math.Clamp(frequencyHz, MinHz, SampleRate / 2 - 100) / SampleRate;
        var cos = Math.Cos(omega);
        var alpha = Math.Sin(omega) / (2 * q);
        var a = Math.Pow(10, gainDb / 40.0);
        var beta = 2 * Math.Sqrt(a) * alpha;
        return type switch
        {
            EqFilterType.Peak => new(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a),
            EqFilterType.LowShelf => new(
                a * (a + 1 - (a - 1) * cos + beta), 2 * a * (a - 1 - (a + 1) * cos), a * (a + 1 - (a - 1) * cos - beta),
                a + 1 + (a - 1) * cos + beta, -2 * (a - 1 + (a + 1) * cos), a + 1 + (a - 1) * cos - beta),
            EqFilterType.HighShelf => new(
                a * (a + 1 + (a - 1) * cos + beta), -2 * a * (a - 1 + (a + 1) * cos), a * (a + 1 + (a - 1) * cos - beta),
                a + 1 - (a - 1) * cos + beta, 2 * (a - 1 - (a + 1) * cos), a + 1 - (a - 1) * cos - beta),
            EqFilterType.BandPass => new(alpha, 0, -alpha, 1 + alpha, -2 * cos, 1 - alpha),
            EqFilterType.LowPass => new((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha),
            EqFilterType.HighPass => new((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha),
            _ => new(1, 0, 0, 1, 0, 0) // All-pass changes phase only.
        };
    }

    private readonly record struct ResponsePoint(double Cos1, double Sin1, double Cos2, double Sin2)
    {
        public static ResponsePoint At(double frequencyHz)
        {
            var omega = 2 * Math.PI * Math.Clamp(frequencyHz, MinHz, SampleRate / 2 - 100) / SampleRate;
            return new(Math.Cos(omega), Math.Sin(omega), Math.Cos(2 * omega), Math.Sin(2 * omega));
        }
    }

    private readonly record struct Biquad(double B0, double B1, double B2, double A0, double A1, double A2)
    {
        public double Power(ResponsePoint p)
        {
            var numeratorReal = B0 + B1 * p.Cos1 + B2 * p.Cos2;
            var numeratorImaginary = B1 * p.Sin1 + B2 * p.Sin2;
            var denominatorReal = A0 + A1 * p.Cos1 + A2 * p.Cos2;
            var denominatorImaginary = A1 * p.Sin1 + A2 * p.Sin2;
            var denominator = denominatorReal * denominatorReal + denominatorImaginary * denominatorImaginary;
            return denominator <= double.Epsilon
                ? 1
                : (numeratorReal * numeratorReal + numeratorImaginary * numeratorImaginary) / denominator;
        }
    }
}
