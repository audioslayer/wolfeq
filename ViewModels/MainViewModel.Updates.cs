using WolfEQ.Services;

namespace WolfEQ.ViewModels;

/// <summary>The version label in the window header: shows the version, or that a newer one is available.</summary>
public sealed partial class MainViewModel
{
    private AppUpdate? _availableUpdate;
    private string? _headerVersionNote;

    /// <summary>Test hook: replaces the GitHub release check.</summary>
    internal Func<Task<AppUpdate?>>? UpdateCheckOverride { get; set; }

    public bool HasUpdateAvailable => _availableUpdate is not null;

    public string HeaderVersionText => _headerVersionNote
        ?? (_availableUpdate is { } update ? $"Update available: {update.Tag}" : AppVersionText);

    public string HeaderVersionToolTip => _availableUpdate is null
        ? "Click to check for updates"
        : $"You have {AppVersionText}. Click to update.";

    /// <summary>Startup check. Never prompts, and stays quiet when offline; the header label shows what it found.</summary>
    public async Task CheckForUpdatesQuietlyAsync()
    {
        try
        {
            SetAvailableUpdate(await FindUpdateAsync());
        }
        catch (Exception ex)
        {
            AddLog($"Startup update check failed: {ex.Message}");
        }
    }

    private Task<AppUpdate?> FindUpdateAsync()
        => UpdateCheckOverride?.Invoke() ?? AppUpdateService.CheckForUpdateAsync();

    private void SetAvailableUpdate(AppUpdate? update)
    {
        _availableUpdate = update;
        UpdateStatus = update is null ? "WolfEQ is up to date." : $"WolfEQ {update.Tag} is available.";
        RaiseHeaderVersionChanged();
    }

    /// <summary>Shows progress in place of the version; null returns to the normal label.</summary>
    private void SetHeaderVersionNote(string? note)
    {
        _headerVersionNote = note;
        RaiseHeaderVersionChanged();
    }

    private async Task ShowBriefHeaderVersionNoteAsync(string note)
    {
        SetHeaderVersionNote(note);
        await Task.Delay(2000);
        if (_headerVersionNote == note) SetHeaderVersionNote(null);
    }

    private void RaiseHeaderVersionChanged()
    {
        OnPropertyChanged(nameof(HeaderVersionText));
        OnPropertyChanged(nameof(HeaderVersionToolTip));
        OnPropertyChanged(nameof(HasUpdateAvailable));
    }
}
