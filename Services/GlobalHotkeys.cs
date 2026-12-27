using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Interop;

namespace WolfEQ.Services;

public enum HotkeyAction
{
    Next,
    Previous,
    ToggleSoftwareEq,
    SwitchCompare
}

/// <summary>A key plus the modifiers held with it.</summary>
public readonly record struct HotkeyGesture(ModifierKeys Modifiers, Key Key)
{
    public static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    /// <summary>Shift alone would take ordinary typing away from every app; F13-F24 are not on normal keyboards.</summary>
    public bool HasRequiredModifier => (Modifiers & ~ModifierKeys.Shift) != 0 || Key is >= Key.F13 and <= Key.F24;

    public bool IsValid => HasRequiredModifier && !IsModifier(Key) && Key is not (Key.Escape or Key.Tab)
        && KeyInterop.VirtualKeyFromKey(Key) != 0;

    /// <summary>Text for people, for example "Ctrl + Alt + Page Up".</summary>
    public override string ToString() => string.Join(" + ", ModifierNames().Append(KeyName(Key)));

    /// <summary>Text for the settings file, for example "Ctrl+Alt+PageUp"; does not depend on the keyboard layout.</summary>
    public string Serialize() => string.Join("+", ModifierNames().Append(Key.ToString()));

    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries);
        var modifiers = ModifierKeys.None;
        foreach (var part in parts[..^1])
        {
            switch (part)
            {
                case "Ctrl": modifiers |= ModifierKeys.Control; break;
                case "Alt": modifiers |= ModifierKeys.Alt; break;
                case "Shift": modifiers |= ModifierKeys.Shift; break;
                case "Win": modifiers |= ModifierKeys.Windows; break;
                default: return false;
            }
        }
        if (!Enum.TryParse<Key>(parts[^1], out var key) || !Enum.IsDefined(key)) return false;
        gesture = new HotkeyGesture(modifiers, key);
        return gesture.IsValid;
    }

    private IEnumerable<string> ModifierNames()
    {
        if (Modifiers.HasFlag(ModifierKeys.Control)) yield return "Ctrl";
        if (Modifiers.HasFlag(ModifierKeys.Alt)) yield return "Alt";
        if (Modifiers.HasFlag(ModifierKeys.Shift)) yield return "Shift";
        if (Modifiers.HasFlag(ModifierKeys.Windows)) yield return "Win";
    }

    private static string KeyName(Key key)
    {
        switch (key)
        {
            case >= Key.D0 and <= Key.D9: return ((char)('0' + (key - Key.D0))).ToString();
            case >= Key.NumPad0 and <= Key.NumPad9: return $"Num {key - Key.NumPad0}";
            case Key.Add: return "Num +";
            case Key.Subtract: return "Num -";
            case Key.Multiply: return "Num *";
            case Key.Divide: return "Num /";
            case Key.Decimal: return "Num .";
            case Key.PageUp: return "Page Up";
            case Key.PageDown: return "Page Down";
            case Key.Return: return "Enter";
            case Key.Back: return "Backspace";
            case Key.CapsLock: return "Caps Lock";
            case Key.PrintScreen: return "Print Screen";
            case Key.Scroll: return "Scroll Lock";
            case Key.Apps: return "Menu";
        }
        var name = key.ToString();
        if (name.StartsWith("Oem", StringComparison.Ordinal))
        {
            // Punctuation keys differ per keyboard layout; show what is printed on this one.
            var character = (char)(MapVirtualKey((uint)KeyInterop.VirtualKeyFromKey(key), 2) & 0xFFFF);
            if (character > ' ') return char.ToUpperInvariant(character).ToString();
            name = name[3..];
        }
        return Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint MapVirtualKey(uint code, uint mapType);
}

public enum HotkeyRegistration { Registered, InUse, Refused }

public interface IHotkeyRegistrar : IDisposable
{
    /// <summary>Raised with the id and the system tick (<see cref="Environment.TickCount"/>) of the key press.</summary>
    event Action<int, int>? Pressed;
    HotkeyRegistration Register(int id, HotkeyGesture gesture);
    void Unregister(int id);
}

/// <summary>
/// RegisterHotKey on a message-only window, so shortcuts don't depend on the editor window or
/// the tray icon. Create, use and dispose it on the UI thread.
/// </summary>
public sealed class Win32HotkeyRegistrar : IHotkeyRegistrar
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private const int AlreadyRegisteredError = 1409;
    private static readonly IntPtr MessageOnlyParent = new(-3);
    private readonly HashSet<int> _ids = [];
    private readonly HwndSource _source;
    private bool _disposed;

    public event Action<int, int>? Pressed;

    public Win32HotkeyRegistrar()
    {
        _source = new HwndSource(new HwndSourceParameters("WolfEQ shortcuts")
        {
            Width = 0, Height = 0, WindowStyle = 0, ParentWindow = MessageOnlyParent
        });
        _source.AddHook(WindowProc);
    }

    public HotkeyRegistration Register(int id, HotkeyGesture gesture)
    {
        // WPF's ModifierKeys values are the same as the MOD_* flags.
        if (RegisterHotKey(_source.Handle, id, (uint)gesture.Modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(gesture.Key)))
        {
            _ids.Add(id);
            return HotkeyRegistration.Registered;
        }
        var error = Marshal.GetLastWin32Error();
        Debug.WriteLine($"RegisterHotKey failed for {gesture}: {new Win32Exception(error).Message}");
        return error == AlreadyRegisteredError ? HotkeyRegistration.InUse : HotkeyRegistration.Refused;
    }

    public void Unregister(int id)
    {
        if (_ids.Remove(id)) UnregisterHotKey(_source.Handle, id);
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != HotkeyMessage) return IntPtr.Zero;
        handled = true;
        if (!_disposed) Pressed?.Invoke(wParam.ToInt32(), GetMessageTime());
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var id in _ids.ToArray()) Unregister(id);
        _source.RemoveHook(WindowProc);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern int GetMessageTime();
}

/// <summary>Saved shortcuts (<c>%LOCALAPPDATA%\WolfEQ\hotkeys.json</c>). Nothing is assigned by default.</summary>
public sealed class HotkeySettings
{
    /// <summary>Test hook: redirects the default settings path away from the real profile.</summary>
    internal static string? DefaultPathOverride { get; set; }

    private static string DefaultPath => DefaultPathOverride ?? Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "WolfEQ", "hotkeys.json");

    private readonly string _path;
    public Dictionary<HotkeyAction, HotkeyGesture> Gestures { get; } = [];

    private HotkeySettings(string path) => _path = path;

    /// <summary>A missing or corrupt file gives no shortcuts; unknown, invalid and duplicate entries are dropped.</summary>
    public static HotkeySettings Load(string? path = null)
    {
        var settings = new HotkeySettings(path ?? DefaultPath);
        try
        {
            if (!File.Exists(settings._path)) return settings;
            var saved = JsonSerializer.Deserialize<Dictionary<string, string?>>(BoundedTextReader.ReadAllText(
                settings._path, BoundedTextReader.SettingsMaxBytes, "Shortcut settings")) ?? [];
            foreach (var action in Enum.GetValues<HotkeyAction>())
            {
                if (saved.TryGetValue(action.ToString(), out var text) && HotkeyGesture.TryParse(text, out var gesture)
                    && !settings.Gestures.ContainsValue(gesture))
                    settings.Gestures[action] = gesture;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            Debug.WriteLine($"Unable to load shortcuts: {ex.Message}");
        }
        return settings;
    }

    public void Save() => AtomicFileWriter.WriteAllText(_path, JsonSerializer.Serialize(
        Gestures.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value.Serialize()),
        new JsonSerializerOptions { WriteIndented = true }));
}
