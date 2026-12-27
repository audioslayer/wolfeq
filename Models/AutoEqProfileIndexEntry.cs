namespace WolfEQ.Models;

public sealed record AutoEqProfileIndexEntry(
    string Name,
    string SourceName,
    string Measurement,
    string EncodedRelativePath,
    string HtmlUrl,
    string Provider = "AutoEQ",
    double? InlinePreampDb = null,
    IReadOnlyList<EqBand>? InlineBands = null)
{
    public string SourceSummary
        => string.IsNullOrWhiteSpace(Measurement)
            ? SourceName
            : $"{SourceName} on {Measurement}";

    public string ShortPath
        => Uri.UnescapeDataString(EncodedRelativePath).Replace('/', '\\');

    /// <summary>AutoEq publishes the measurements for everything except crinacle.</summary>
    public bool HasTargetCurve
        => Provider == "AutoEQ" && InlineBands is null && !ShortPath.StartsWith("crinacle\\", StringComparison.OrdinalIgnoreCase);
}
