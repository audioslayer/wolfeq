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
