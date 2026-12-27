using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WolfEQ.ViewModels;

/// <summary>One row in the Software EQ endpoint picker.</summary>
public sealed class SystemEqEndpointOption : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isApoActive;
    private bool _enhancementsDisabled;
    private string _statusText = string.Empty;
    private string _presetNote = string.Empty;
    private IReadOnlyList<OutputPresetChoice> _presetChoices = [OutputPresetChoice.NoChange];
    private OutputPresetChoice _selectedPresetChoice = OutputPresetChoice.NoChange;

    public SystemEqEndpointOption(string id, string guid, string name, string description, bool isDefault, bool isFiio)
    {
        Id = id;
        Guid = guid;
        Name = name;
        Description = description;
        IsDefault = isDefault;
        IsFiio = isFiio;
    }

    public string Id { get; }
    public string Guid { get; }
    public string Name { get; }
    public string Description { get; }
    public bool IsDefault { get; }
    public bool IsFiio { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public bool IsApoActive
    {
        get => _isApoActive;
        set => SetField(ref _isApoActive, value);
    }

    public bool EnhancementsDisabled
    {
        get => _enhancementsDisabled;
        set => SetField(ref _enhancementsDisabled, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetField(ref _statusText, value);
    }

    /// <summary>"No change", then the library presets.</summary>
    public IReadOnlyList<OutputPresetChoice> PresetChoices => _presetChoices;

    /// <summary>The preset to open when this output becomes the Windows default.</summary>
    public OutputPresetChoice SelectedPresetChoice
    {
        get => _selectedPresetChoice;
        set
        {
            // A ComboBox pushes null while its items are replaced; that is not a pick.
            if (value is null || value == _selectedPresetChoice)
            {
                return;
            }

            _selectedPresetChoice = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedPresetChoice)));
            PresetPicked?.Invoke(this);
        }
    }

    public string PresetNote
    {
        get => _presetNote;
        set => SetField(ref _presetNote, value);
    }

    /// <summary>The user picked a preset (not raised by <see cref="SetPresetChoices"/>).</summary>
    public event Action<SystemEqEndpointOption>? PresetPicked;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetPresetChoices(IReadOnlyList<OutputPresetChoice> choices, OutputPresetChoice selected)
    {
        if (!_presetChoices.SequenceEqual(choices))
        {
            // Clear the ComboBox before its items change: it can't match a selection that arrives
            // while it is replacing them, and would stay blank.
            _selectedPresetChoice = null!;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedPresetChoice)));
            _presetChoices = choices;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PresetChoices)));
        }

        _selectedPresetChoice = selected;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedPresetChoice)));
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>One entry in an output's preset list. A null name means the EQ stays as it is.</summary>
public sealed record OutputPresetChoice(string? PresetName, string Label, bool IsMissing = false)
{
    public static readonly OutputPresetChoice NoChange = new(null, "No change");

    public override string ToString() => Label;
}
