using System.Net.Http;
using WolfEQ.Services;
using WolfEQ.ViewModels;
using Xunit;

namespace WolfEQ.Tests;

public sealed class HeaderVersionTests
{
    private static readonly AppUpdate Newer = new("v9.9.9", "9.9.9", "WolfEQ-Setup-9.9.9.exe", "https://github.com/audioslayer/wolfeq/releases/download/v9.9.9/WolfEQ-Setup-9.9.9.exe");

    [Fact]
    public async Task ShowsTheVersionUntilANewerOneIsFound()
    {
        var model = new MainViewModel { UpdateCheckOverride = () => Task.FromResult<AppUpdate?>(null) };
        await model.CheckForUpdatesQuietlyAsync();
        Assert.Equal(model.AppVersionText, model.HeaderVersionText);
        Assert.False(model.HasUpdateAvailable);

        var raised = new List<string?>();
        model.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        model.UpdateCheckOverride = () => Task.FromResult<AppUpdate?>(Newer);
        await model.CheckForUpdatesQuietlyAsync();

        Assert.Equal("Update available: v9.9.9", model.HeaderVersionText);
        Assert.True(model.HasUpdateAvailable);
        Assert.Contains(nameof(MainViewModel.HeaderVersionText), raised);
        Assert.Contains(nameof(MainViewModel.HasUpdateAvailable), raised);
    }

    [Fact]
    public async Task StartupCheckStaysQuietWhenOffline()
    {
        var model = new MainViewModel { UpdateCheckOverride = () => throw new HttpRequestException("offline") };

        await model.CheckForUpdatesQuietlyAsync();

        Assert.Equal(model.AppVersionText, model.HeaderVersionText);
        Assert.False(model.HasUpdateAvailable);
    }

    [Fact]
    public void DecliningAnUpdateKeepsTheLabel()
    {
        var model = new MainViewModel
        {
            UpdateCheckOverride = () => Task.FromResult<AppUpdate?>(Newer),
            ConfirmationDialog = _ => false
        };

        model.CheckForUpdatesCommand.Execute(null);

        Assert.Equal("Update available: v9.9.9", model.HeaderVersionText);
    }
}
