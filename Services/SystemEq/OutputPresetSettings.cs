using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WolfEQ.Services.SystemEq;

/// <summary>
/// Which library preset each Windows output uses (<c>system-eq-outputs.json</c>, next to
/// <c>system-eq.json</c>). Off by default.
/// </summary>
public sealed class OutputPresetSettings
{
    public const string FileName = "system-eq-outputs.json";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>Includes outputs that are unplugged right now.</summary>
    [JsonPropertyName("outputs")]
    public List<OutputPresetAssignment> Outputs { get; set; } = [];

    /// <summary>
    /// The default output WolfEQ last dealt with. A different default at startup means Windows
    /// changed it while WolfEQ was closed.
    /// </summary>
    [JsonPropertyName("lastOutputId")]
    public string? LastOutputId { get; set; }

    [JsonIgnore]
    public string FilePath { get; private set; } = string.Empty;

    /// <summary>Loads the settings; a missing, oversized, or corrupt file yields defaults.</summary>
    public static OutputPresetSettings Load(string filePath)
    {
        OutputPresetSettings? settings = null;
        try
        {
            if (File.Exists(filePath))
            {
                settings = JsonSerializer.Deserialize<OutputPresetSettings>(BoundedTextReader.ReadAllText(
                    filePath, BoundedTextReader.SettingsMaxBytes, "Output preset settings"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            settings = null;
        }

        settings ??= new OutputPresetSettings();
        settings.Outputs = (settings.Outputs ?? [])
            .Where(output => output is not null && !string.IsNullOrWhiteSpace(output.EndpointId) && !string.IsNullOrWhiteSpace(output.PresetName))
            .DistinctBy(output => output.EndpointId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        settings.FilePath = filePath;
        return settings;
    }

    public string? PresetNameFor(string endpointId)
        => Outputs.FirstOrDefault(output => string.Equals(output.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase))?.PresetName;

    /// <summary>Null means "No change" and removes the entry.</summary>
    public void Assign(string endpointId, string? presetName)
    {
        Outputs.RemoveAll(output => string.Equals(output.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase));
        if (presetName is not null)
        {
            Outputs.Add(new OutputPresetAssignment { EndpointId = endpointId, PresetName = presetName });
        }
    }

    public void Save() => AtomicFileWriter.WriteAllText(FilePath,
        JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class OutputPresetAssignment
{
    /// <summary>Full IMMDevice id.</summary>
    [JsonPropertyName("endpointId")]
    public string EndpointId { get; set; } = string.Empty;

    /// <summary>Library presets are identified by name; renaming one in WolfEQ updates this.</summary>
    [JsonPropertyName("preset")]
    public string PresetName { get; set; } = string.Empty;
}
