using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WolfEQ.Services;

/// <summary>Local labels for the last EQ written to each physical device's slots.</summary>
public sealed class DeviceSlotNameService(string? directory = null)
{
    private readonly string _directory = directory ?? DeviceBindingSettings.DataDirectory;

    private const string NameFile = "slot-names";
    private const string MeasurementFile = "slot-headphones";

    private string FilePath(string devicePath, string profileId, string kind)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            devicePath.ToUpperInvariant() + "\n" + profileId)));
        return Path.Combine(_directory, $"{kind}-{key}.json");
    }

    public Dictionary<byte, string> Load(string? devicePath, string profileId) => Load(devicePath, profileId, NameFile);

    /// <summary>The AutoEq measurement behind each slot's EQ, for slots written from an AutoEq preset.</summary>
    public Dictionary<byte, string> LoadMeasurements(string? devicePath, string profileId) => Load(devicePath, profileId, MeasurementFile);

    private Dictionary<byte, string> Load(string? devicePath, string profileId, string kind)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return [];
        var path = FilePath(devicePath, profileId, kind);
        if (!File.Exists(path)) return [];
        var json = BoundedTextReader.ReadAllText(path, BoundedTextReader.SettingsMaxBytes, "Device slot names");
        return JsonSerializer.Deserialize<Dictionary<byte, string>>(json) ?? [];
    }

    /// <summary>Carries a device's names to its new USB path. Never replaces names already there.</summary>
    public void CopyToNewPath(string oldPath, string newPath, string profileId)
    {
        foreach (var kind in new[] { NameFile, MeasurementFile })
        {
            var source = FilePath(oldPath, profileId, kind);
            var target = FilePath(newPath, profileId, kind);
            if (File.Exists(source) && !File.Exists(target)) File.Copy(source, target);
        }
    }

    public void Save(string devicePath, string profileId, byte slotId, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var names = Load(devicePath, profileId);
        names[slotId] = name.Trim();
        AtomicFileWriter.WriteAllText(FilePath(devicePath, profileId, NameFile), JsonSerializer.Serialize(names));
    }

    /// <summary>Null forgets the slot's headphone, for EQ that is not from an AutoEq measurement.</summary>
    public void SaveMeasurement(string devicePath, string profileId, byte slotId, string? measurementPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        var paths = LoadMeasurements(devicePath, profileId);
        if (paths.GetValueOrDefault(slotId) == measurementPath) return;
        if (measurementPath is null) paths.Remove(slotId);
        else paths[slotId] = measurementPath;
        AtomicFileWriter.WriteAllText(FilePath(devicePath, profileId, MeasurementFile), JsonSerializer.Serialize(paths));
    }
}
