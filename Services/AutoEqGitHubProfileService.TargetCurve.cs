using WolfEQ.Models;

namespace WolfEQ.Services;

public sealed partial class AutoEqGitHubProfileService
{
    private const string RawResultsRoot = "https://raw.githubusercontent.com/jaakkopasanen/AutoEq/master/results/";
    private const string SourcePathPrefix = "Source path: ";
    private const string SourcePathSuffix = ". Imported offline;";

    /// <summary>
    /// The AutoEq results path a preset was downloaded from, or null when there is no measurement to show:
    /// OPRA and hand-made presets, and crinacle's, whose measurement files AutoEq does not publish.
    /// Saved presets keep the path in their description, so this also works after a restart.
    /// </summary>
    internal static string? FindMeasurementPath(EqPreset? preset)
    {
        if (preset is null || !preset.SourceName.StartsWith("AutoEq / ", StringComparison.Ordinal)) return null;
        var start = preset.Description.IndexOf(SourcePathPrefix, StringComparison.Ordinal);
        var end = preset.Description.LastIndexOf(SourcePathSuffix, StringComparison.Ordinal);
        if (start < 0 || end <= start + SourcePathPrefix.Length) return null;
        var path = preset.Description[(start + SourcePathPrefix.Length)..end];
        var segments = path.Split('\\');
        return segments.Length < 2
            || segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or ".." || segment.Contains('/'))
            || segments[0].Equals("crinacle", StringComparison.OrdinalIgnoreCase)
            ? null
            : path;
    }

    internal static string SourceNameFor(string measurementPath) => $"AutoEq / {measurementPath.Split('\\')[0]}";

    /// <summary>A description <see cref="FindMeasurementPath"/> can read back.</summary>
    internal static string DescribeSource(string intro, string measurementPath)
        => $"{intro} {SourcePathPrefix}{measurementPath}{SourcePathSuffix} no device writes were sent.";

    /// <summary>
    /// The measurement for a slot known only by its name: an AutoEq preset name, or just the headphone.
    /// Several people may have measured a headphone; oratory1990 comes first.
    /// </summary>
    public async Task<string?> FindMeasurementByNameAsync(string presetName, CancellationToken cancellationToken)
        => FindMeasurementByName(await GetIndexAsync(cancellationToken), presetName);

    internal static string? FindMeasurementByName(IEnumerable<AutoEqProfileIndexEntry> index, string presetName)
    {
        var usable = index.Where(entry => entry.HasTargetCurve).ToArray();
        var paths = usable.Where(entry => BuildImportedProfileName(entry, "AutoEq") == presetName)
            .Select(entry => entry.ShortPath).Distinct().Take(2).ToArray();
        if (paths.Length > 0) return paths.Length == 1 ? paths[0] : null;
        return usable.Where(entry => entry.Name.Equals(presetName.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.SourceName.Equals("oratory1990", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(entry => entry.ShortPath).FirstOrDefault();
    }

    internal static string BuildMeasurementUrl(string path)
    {
        var segments = path.Split('\\').Select(Uri.EscapeDataString).ToArray();
        return $"{RawResultsRoot}{string.Join('/', segments)}/{segments[^1]}.csv";
    }

    public async Task<TargetCurve> DownloadTargetCurveAsync(string path, CancellationToken cancellationToken)
        => TargetCurve.ParseAutoEqCsv(await GetLimitedStringAsync(
            BuildMeasurementUrl(path),
            MaximumProfileBytes,
            "AutoEq measurement",
            cancellationToken).ConfigureAwait(false));
}
