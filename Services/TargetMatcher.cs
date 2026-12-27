using WolfEQ.Models;

namespace WolfEQ.Services;

/// <summary>What a device can play, so a matched EQ always fits on it.</summary>
public sealed record TargetMatchLimits(int BandCount, double MinGainDb, double MaxGainDb, double MinQ, Func<EqFilterType, double> MaxQ, Func<EqFilterType, bool> Supports);

/// <summary>
/// Fits a set of bands to the EQ a headphone needs to reach its target. Same idea as AutoEq: a shelf at each end,
/// peaks in between, then small steps on every band until the curve stops getting closer. Pure and repeatable.
/// <para>
/// It deliberately does not chase everything. Boosts stop at 6 dB so there is headroom left, and above 10 kHz, where
/// measurements change with how the headphone sits, it follows the average level instead of every wiggle.
/// </para>
/// </summary>
public static class TargetMatcher
{
    public const double MaxBoostDb = 6;
    private const double ReliableToHz = 10000;
    private const double PeakToHz = 9000;
    private const int GridPoints = 160;
    private static readonly double[] Grid = Enumerable.Range(0, GridPoints)
        .Select(index => 20 * Math.Pow(1000, index / (GridPoints - 1.0))).ToArray();

    // Deep bass and high treble count for less: they are the least reliable and the least audible.
    private static readonly double[] Weights = Array.ConvertAll(Grid, f => f < 30 ? 0.4 : f > ReliableToHz ? 0.25 : 1.0);

    public static IReadOnlyList<EqBand> Match(TargetCurve curve, TargetMatchLimits limits)
    {
        var goal = BuildGoal(curve, limits);
        var bands = new List<Candidate>();
        // With very few bands every one is needed in the midrange, so the treble shelf is only used from 8 bands up.
        if (limits.BandCount >= 4 && limits.Supports(EqFilterType.LowShelf)) bands.Add(new(EqFilterType.LowShelf, 105, 0, 0.7));
        if (limits.BandCount >= 8 && limits.Supports(EqFilterType.HighShelf)) bands.Add(new(EqFilterType.HighShelf, ReliableToHz, 0, 0.7));
        foreach (var shelf in bands) shelf.Update();
        Refine(bands, goal, limits, rounds: 12);

        while (bands.Count < limits.BandCount)
        {
            bands.Add(NextPeak(bands, goal, limits));
            Refine(bands, goal, limits, rounds: 3);
        }

        Refine(bands, goal, limits, rounds: 40);
        return bands.Select(ToBand).OrderBy(band => band.FrequencyHz)
            .Select((band, index) => { band.Number = index + 1; return band; }).ToArray();
    }

    /// <summary>Average distance in dB between the EQ and what the headphone needs, over the range that can be trusted.</summary>
    public static double AverageErrorDb(TargetCurve curve, IReadOnlyCollection<EqBand> bands)
        => Grid.Where(f => f is >= 40 and <= ReliableToHz).Average(f => Math.Abs(curve.GainDb(f) - EqResponse.GainDb(f, bands)));

    private static double[] BuildGoal(TargetCurve curve, TargetMatchLimits limits)
    {
        var treble = Grid.Where(f => f > ReliableToHz && f < 16000).Average(curve.GainDb);
        var highest = Math.Min(MaxBoostDb, limits.MaxGainDb);
        return Array.ConvertAll(Grid, f => Math.Clamp(f > ReliableToHz ? treble : curve.GainDb(f), limits.MinGainDb, highest));
    }

    /// <summary>A peak over the widest, tallest gap that is left.</summary>
    private static Candidate NextPeak(List<Candidate> bands, double[] goal, TargetMatchLimits limits)
    {
        var gap = new double[GridPoints];
        for (var i = 0; i < GridPoints; i++) gap[i] = goal[i] - bands.Sum(band => band.Response[i]);

        int bestStart = 0, bestEnd = 0;
        var bestArea = -1.0;
        for (var start = 0; start < GridPoints;)
        {
            var end = start;
            var area = 0.0;
            while (end < GridPoints && Math.Sign(gap[end]) == Math.Sign(gap[start])) area += Math.Abs(gap[end]) * Weights[end++];
            if (area > bestArea && Grid[start] < PeakToHz) (bestArea, bestStart, bestEnd) = (area, start, end - 1);
            start = Math.Max(end, start + 1);
        }

        var top = bestStart;
        for (var i = bestStart; i <= bestEnd; i++) if (Math.Abs(gap[i]) > Math.Abs(gap[top]) && Grid[i] <= PeakToHz) top = i;
        var octaves = Math.Max(0.3, Math.Log2(Grid[bestEnd] / Grid[bestStart]) / 2);
        var peak = new Candidate(EqFilterType.Peak, Grid[top], gap[top], 1.4 / octaves);
        peak.Limit(limits);
        peak.Update();
        return peak;
    }

    /// <summary>Tries a small step up and down on every setting and keeps what helps; halves the steps when nothing does.</summary>
    private static void Refine(List<Candidate> bands, double[] goal, TargetMatchLimits limits, int rounds)
    {
        if (bands.Count == 0) return;
        var total = new double[GridPoints];
        foreach (var band in bands) for (var i = 0; i < GridPoints; i++) total[i] += band.Response[i];
        var error = Error(total, goal, null, null);
        var step = 1.0;
        for (var round = 0; round < rounds && step > 0.02; round++)
        {
            var improved = false;
            for (var index = 0; index < bands.Count; index++)
            {
                for (var setting = 0; setting < 3; setting++)
                {
                    foreach (var direction in new[] { 1, -1 })
                    {
                        var current = bands[index];
                        if (current.Type != EqFilterType.Peak && setting != 1) continue; // Shelves only change gain.
                        var trial = current.Step(setting, direction * step);
                        trial.Limit(limits);
                        trial.Update();
                        var trialError = Error(total, goal, current.Response, trial.Response);
                        if (trialError >= error - 1e-9) continue;
                        for (var i = 0; i < GridPoints; i++) total[i] += trial.Response[i] - current.Response[i];
                        bands[index] = trial;
                        error = trialError;
                        improved = true;
                        break;
                    }
                }
            }

            if (!improved) step /= 2;
        }
    }

    private static double Error(double[] total, double[] goal, double[]? without, double[]? with)
    {
        var sum = 0.0;
        for (var i = 0; i < GridPoints; i++)
        {
            var gain = without is null ? total[i] : total[i] - without[i] + with![i];
            sum += Weights[i] * (gain - goal[i]) * (gain - goal[i]);
        }

        return sum;
    }

    private static EqBand ToBand(Candidate band) => new()
    {
        FilterType = band.Type, FrequencyHz = (int)Math.Round(band.FrequencyHz), GainDb = band.GainDb, Q = band.Q
    };

    private sealed class Candidate(EqFilterType type, double frequencyHz, double gainDb, double q)
    {
        public EqFilterType Type { get; } = type;
        public double FrequencyHz { get; private set; } = frequencyHz;
        public double GainDb { get; private set; } = gainDb;
        public double Q { get; private set; } = q;
        public double[] Response { get; private set; } = [];

        public Candidate Step(int setting, double amount) => setting switch
        {
            0 => new(Type, FrequencyHz * Math.Pow(2, amount * 0.25), GainDb, Q),
            1 => new(Type, FrequencyHz, GainDb + amount, Q),
            _ => new(Type, FrequencyHz, GainDb, Q * Math.Pow(2, amount * 0.5))
        };

        public void Limit(TargetMatchLimits limits)
        {
            if (Type == EqFilterType.Peak) FrequencyHz = Math.Clamp(FrequencyHz, 20, PeakToHz);
            GainDb = Math.Clamp(GainDb, Math.Max(-12, limits.MinGainDb), Math.Min(MaxBoostDb, limits.MaxGainDb));
            // Narrow treble peaks would copy one person's ear, not the headphone.
            var narrowest = Math.Min(limits.MaxQ(Type), FrequencyHz > 5000 ? 3 : 5);
            Q = Math.Clamp(Q, Math.Max(0.4, limits.MinQ), narrowest);
        }

        public void Update()
        {
            var band = ToBand(this);
            Response = Array.ConvertAll(Grid, f => EqResponse.BandGainDb(f, band));
        }
    }
}
