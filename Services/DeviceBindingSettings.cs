using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using WolfEQ.Models;

namespace WolfEQ.Services;

public sealed class DeviceBindingSettings
{
    public string? UsbPath { get; set; }
    public ulong? BluetoothAddress { get; set; }
    public string BluetoothName { get; set; } = "K13";
    public string Name { get; set; } = "Desk K13";
    public bool AutoSlotLighting { get; set; }
    /// <summary>Last used model, so an unplugged device still opens as itself.</summary>
    public string? ProfileId { get; set; }
    public bool SetupCompleted { get; set; }

    internal static bool Exists => File.Exists(SettingsPath);

    /// <summary>Test hook: keeps tests away from the user's saved device, slot names and lights.</summary>
    internal static string? DataDirectoryOverride { get; set; }

    internal static string DataDirectory => DataDirectoryOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WolfEQ");

    private static string SettingsPath => Path.Combine(DataDirectory, "device-binding.json");

    /// <summary>
    /// True when a USB path changed but still names the same model and interface. Windows changes the rest of the path
    /// after a driver update or on another port, and may add a revision (rev_0115).
    /// </summary>
    internal static bool IsSameModelOnNewPath(string? oldPath, string? newPath)
    {
        if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath)
            || string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return false;
        // Some devices change their USB ID with a mode (KA15: 0103 = UAC 1.0, 0104 = UAC 2.0). A profile lists those as
        // AlternateProductIds, and they all count as the same unit.
        static string? ModelPid(string path)
        {
            var pid = PathId(path, "pid");
            if (pid is null || !ushort.TryParse(pid, System.Globalization.NumberStyles.HexNumber, null, out var id)) return pid;
            var primary = FiioDeviceProfiles.All.FirstOrDefault(p => p.AlternateProductIds?.Contains(id) == true)?.ProductId;
            return primary is ushort main ? main.ToString("X4") : pid;
        }
        return PathId(oldPath, "vid") is not null && PathId(oldPath, "pid") is not null
            && PathId(oldPath, "vid") == PathId(newPath, "vid")
            && ModelPid(oldPath) == ModelPid(newPath)
            && (IsFiioSerialPath(newPath) || new[] { "mi", "col" }.All(key => PathId(oldPath, key) == PathId(newPath, key)));
    }

    /// <summary>
    /// True when the path changed because the device itself did: another USB mode (KA15), or the K15 seen with or without its
    /// USB audio cable. The same USB ID on another path can be a second identical unit, so it does not count.
    /// </summary>
    internal static bool IsSameUnitInAnotherMode(string? oldPath, string? newPath)
        => IsSameModelOnNewPath(oldPath, newPath)
           && (PathId(oldPath!, "pid") != PathId(newPath!, "pid") || IsFiioSerialPath(newPath!));

    private static bool IsFiioSerialPath(string path)
        => ushort.TryParse(PathId(path, "pid"), System.Globalization.NumberStyles.HexNumber, null, out var id)
           && FiioDeviceProfiles.All.Any(p => p.UsesFiioSerial && p.HasProductId(id));

    private static string? PathId(string path, string key)
    {
        var match = Regex.Match(path, $@"[#&\\]{key}_?([0-9a-f]+)(?=[#&\\])", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    public static DeviceBindingSettings Load()
    {
        if (!File.Exists(SettingsPath)) return new();
        return JsonSerializer.Deserialize<DeviceBindingSettings>(BoundedTextReader.ReadAllText(
            SettingsPath, BoundedTextReader.SettingsMaxBytes, "Device binding")) ?? new();
    }

    public void Save() => AtomicFileWriter.WriteAllText(SettingsPath,
        JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}
