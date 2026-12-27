using System.ComponentModel;
using System.Diagnostics;
using WolfEQ.Services;

namespace WolfEQ.ViewModels;

/// <summary>
/// The shortcut rows in Settings and the registrations behind them. Does nothing until
/// <see cref="Start"/> is called, so a plain view model never touches Windows or the settings file.
/// </summary>
public sealed class HotkeysViewModel(Action<HotkeyAction, int> invoke) : INotifyPropertyChanged, IDisposable
{
    private const string RecordingHint = "Hold Ctrl, Alt or Win and press a key. Esc cancels.";
    private IHotkeyRegistrar? _registrar;
    private HotkeySettings? _settings;
    private HotkeyRow? _recording;

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<HotkeyRow> Rows { get; } =
    [
        new(HotkeyAction.Next, "Next slot or preset"),
        new(HotkeyAction.Previous, "Previous slot or preset"),
        new(HotkeyAction.ToggleSoftwareEq, "Software EQ on or off"),
        new(HotkeyAction.SwitchCompare, "Switch A/B")
    ];

    public bool IsRecording => _recording is not null;

    public void Start(IHotkeyRegistrar registrar, HotkeySettings? settings = null)
    {
        if (_registrar is not null) throw new InvalidOperationException("Shortcuts are already started.");
        _settings = settings ?? HotkeySettings.Load();
        _registrar = registrar;
        _registrar.Pressed += OnPressed;
        foreach (var row in Rows)
            row.Gesture = _settings.Gestures.TryGetValue(row.Action, out var gesture) ? gesture : null;
        RegisterAll();
    }

    /// <summary>Turns every shortcut off until recording ends, so pressing one records it instead of running it.</summary>
    public void BeginRecording(HotkeyRow row)
    {
        if (_registrar is null) return;
        CancelRecording();
        foreach (var other in Rows) _registrar.Unregister(Id(other));
        SetRecording(row);
        row.SetMessage(RecordingHint);
    }

    /// <summary>Shows the pressed keys in the row. False (with the reason in the row) when they can't be used.</summary>
    public bool Preview(HotkeyGesture gesture)
    {
        if (_recording is not { } row) return false;
        row.Pending = null;
        if (!gesture.HasRequiredModifier)
        {
            row.SetMessage("Add Ctrl, Alt or Win. Only F13 to F24 work on their own.", isProblem: true);
            return false;
        }
        if (!gesture.IsValid)
        {
            row.SetMessage("That key can't be used. Try another.", isProblem: true);
            return false;
        }
        if (Rows.FirstOrDefault(other => other != row && other.Gesture == gesture) is { } owner)
        {
            row.SetMessage($"{gesture} is already used for \"{owner.Label}\".", isProblem: true);
            return false;
        }
        row.Pending = gesture;
        row.SetMessage(RecordingHint);
        return true;
    }

    /// <summary>Saves the previewed keys if Windows accepts them; otherwise the row keeps what it had.</summary>
    public void Commit()
    {
        if (_recording is not { Pending: { } gesture } row) return;
        SetRecording(null);
        var result = _registrar!.Register(Id(row), gesture);
        if (result == HotkeyRegistration.Registered)
        {
            row.Gesture = gesture;
            RegisterAll(except: row);
            row.SetMessage("");
            Save(row);
        }
        else
        {
            RegisterAll();
            row.SetMessage(result == HotkeyRegistration.InUse
                ? $"{gesture} is already used by another app or Windows. Pick different keys."
                : $"Windows didn't accept {gesture}. Pick different keys.", isProblem: true);
        }
    }

    public void CancelRecording()
    {
        if (_recording is null) return;
        SetRecording(null);
        RegisterAll();
    }

    public void Clear(HotkeyRow row)
    {
        if (_registrar is null) return;
        CancelRecording();
        _registrar.Unregister(Id(row));
        row.Gesture = null;
        row.SetMessage("");
        Save(row);
    }

    public void Dispose()
    {
        if (_registrar is null) return;
        _registrar.Pressed -= OnPressed;
        _registrar.Dispose();
        _registrar = null;
    }

    private void RegisterAll(HotkeyRow? except = null)
    {
        foreach (var row in Rows)
        {
            if (row == except) continue;
            row.SetMessage("");
            if (row.Gesture is not { } gesture) continue;
            var result = _registrar!.Register(Id(row), gesture);
            if (result == HotkeyRegistration.InUse)
                row.SetMessage($"Not working: another app or Windows is using {gesture}.", isProblem: true);
            else if (result == HotkeyRegistration.Refused)
                row.SetMessage($"Not working: Windows didn't accept {gesture}.", isProblem: true);
        }
    }

    private void Save(HotkeyRow changed)
    {
        _settings!.Gestures.Clear();
        foreach (var row in Rows)
            if (row.Gesture is { } gesture) _settings.Gestures[row.Action] = gesture;
        try { _settings.Save(); }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to save shortcuts: {ex.Message}");
            changed.SetMessage("Could not save this change. It applies until WolfEQ closes.", isProblem: true);
        }
    }

    private void SetRecording(HotkeyRow? row)
    {
        if (_recording is not null) _recording.IsRecording = false;
        _recording = row;
        if (row is not null) row.IsRecording = true;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRecording)));
    }

    private void OnPressed(int id, int tick)
    {
        // A press can still be in the message queue when recording starts.
        if (!IsRecording && Rows.FirstOrDefault(row => Id(row) == id) is { Gesture: not null } pressed)
            invoke(pressed.Action, tick);
    }

    private static int Id(HotkeyRow row) => (int)row.Action + 1;
}

public sealed class HotkeyRow(HotkeyAction action, string label) : INotifyPropertyChanged
{
    private HotkeyGesture? _gesture;
    private HotkeyGesture? _pending;
    private bool _isRecording;

    public event PropertyChangedEventHandler? PropertyChanged;

    public HotkeyAction Action { get; } = action;
    public string Label { get; } = label;
    public HotkeyGesture? Gesture { get => _gesture; internal set { _gesture = value; Refresh(); } }
    public bool HasGesture => _gesture is not null;
    public bool IsRecording { get => _isRecording; internal set { _isRecording = value; _pending = null; Refresh(); } }
    public string KeysText => _isRecording ? _pending?.ToString() ?? "Press keys..." : _gesture?.ToString() ?? "Not set";
    public string AccessibleName => $"{Label} shortcut: {KeysText}";
    public string Message { get; private set; } = "";
    public bool HasMessage => Message.Length > 0;
    public bool IsProblem { get; private set; }
    internal HotkeyGesture? Pending { get => _pending; set { _pending = value; Refresh(); } }

    internal void SetMessage(string message, bool isProblem = false)
    {
        Message = message;
        IsProblem = isProblem;
        Refresh();
    }

    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
