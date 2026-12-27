using System.Globalization;
using System.IO;

namespace WolfEQ.Services;

/// <summary>
/// The EQ a headphone needs to reach its target: target minus measurement, in dB per frequency.
/// The graph shows EQ gain, so this is the only form of a target that can be compared with the curve on it.
/// </summary>
public sealed class TargetCurve
{
    private const double AlignFromHz = 500;
    private const double AlignToHz = 2000;
    private const int MinimumPoints = 20;
    private readonly double[] _logFrequencies;
    private readonly double[] _gains;

    private TargetCurve(double[] frequencies, double[] gains)
    {
        MinFrequencyHz = frequencies[0];
        MaxFrequencyHz = frequencies[^1];
        _logFrequencies = Array.ConvertAll(frequencies, Math.Log);
        _gains = gains;
    }

    public double MinFrequencyHz { get; }
    public double MaxFrequencyHz { get; }

    /// <summary>Interpolated along the logarithmic frequency axis; the end values hold outside the measured range.</summary>
    public double GainDb(double frequencyHz)
    {
        var x = Math.Log(Math.Clamp(frequencyHz, MinFrequencyHz, MaxFrequencyHz));
        var index = Array.BinarySearch(_logFrequencies, x);
        if (index >= 0) return _gains[index];
        var right = Math.Clamp(~index, 1, _gains.Length - 1);
        var left = right - 1;
        var t = (x - _logFrequencies[left]) / (_logFrequencies[right] - _logFrequencies[left]);
        return _gains[left] + (_gains[right] - _gains[left]) * Math.Clamp(t, 0, 1);
    }

    /// <summary>Reads the per-headphone CSV that AutoEq stores next to its ParametricEQ.txt.</summary>
    public static TargetCurve ParseAutoEqCsv(string csv)
    {
        using var reader = new StringReader(csv.TrimStart('\uFEFF'));
        var header = (reader.ReadLine() ?? string.Empty).Split(',', StringSplitOptions.TrimEntries);
        int Column(string name) => Array.FindIndex(header, cell => cell.Equals(name, StringComparison.OrdinalIgnoreCase));
        var frequencyColumn = Column("frequency");
        var measuredColumn = Column("smoothed"); // Already smoothed by AutoEq, so it is not smoothed again here.
        var targetColumn = Column("target");
        var presetColumn = Column("parametric_eq");
        if (frequencyColumn < 0 || measuredColumn < 0 || targetColumn < 0)
        {
            throw new FormatException("The AutoEq measurement is not in the expected format.");
        }

        var frequencies = new List<double>();
        var gains = new List<double>();
        var offsetSum = 0.0;
        var offsetCount = 0;
        while (reader.ReadLine() is { } line)
        {
            var cells = line.Split(',');
            if (!TryRead(cells, frequencyColumn, out var frequency) || !TryRead(cells, measuredColumn, out var measured)
                || !TryRead(cells, targetColumn, out var target)
                || frequency <= 0 || (frequencies.Count > 0 && frequency <= frequencies[^1]))
            {
                continue;
            }

            var needed = target - measured;
            frequencies.Add(frequency);
            gains.Add(needed);
            if (frequency is >= AlignFromHz and <= AlignToHz)
            {
                // A file without the preset column is aligned to 0 dB instead.
                offsetSum += needed - (TryRead(cells, presetColumn, out var preset) ? preset : 0);
                offsetCount++;
            }
        }

        if (frequencies.Count < MinimumPoints || offsetCount == 0)
        {
            throw new FormatException("The AutoEq measurement has too few usable points.");
        }

        // Level alignment. A constant offset is only loudness, so remove the mean offset over 500 Hz to 2 kHz,
        // where measurements agree best. It is measured against AutoEq's own preset, not 0 dB: many headphones
        // need a real cut or boost there, and centring on 0 dB would draw the line up to 3 dB away from the
        // very preset that reaches the target.
        var offset = offsetSum / offsetCount;
        return new TargetCurve([.. frequencies], [.. gains.Select(gain => gain - offset)]);
    }

    private static bool TryRead(string[] cells, int column, out double value)
    {
        value = 0;
        return column >= 0 && column < cells.Length
            && double.TryParse(cells[column], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }
}
