using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using WolfEQ.Services;
using WolfEQ.ViewModels;
using WolfEQ.Views;
using Xunit;

namespace WolfEQ.Tests;

/// <summary>Drives the "press keys" buttons in Settings › Shortcuts with a fake registrar.</summary>
internal static class HotkeyViewChecks
{
    public static void Verify()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wolfeq-hotkeys-{Guid.NewGuid():N}.json");
        var keys = new FakeHotkeyRegistrar();
        var model = new HotkeysViewModel((_, _) => { });
        model.Start(keys, HotkeySettings.Load(path));
        var panel = new GlobalShortcutsPanel { DataContext = model };
        StudioViewChecks.Layout(panel, 420, 500);
        Button RecordButton(HotkeyRow row) => StudioViewChecks.Descendants(panel).OfType<Button>()
            .First(button => ReferenceEquals(button.DataContext, row));
        // A message-only window: key events need a source, but nothing is shown or focused.
        using var source = new HwndSource(new HwndSourceParameters("hotkey test") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        bool Send(Button button, RoutedEvent routedEvent, Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routedEvent };
            button.RaiseEvent(args);
            return args.Handled;
        }

        var row = model.Rows[0];
        var record = RecordButton(row);
        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(row.IsRecording);
        Assert.False(Send(record, Keyboard.PreviewKeyDownEvent, Key.Tab));
        Assert.True(Send(record, Keyboard.PreviewKeyDownEvent, Key.Escape));
        Assert.False(row.IsRecording);

        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(Send(record, Keyboard.PreviewKeyDownEvent, Key.F13));
        Assert.Equal("F13", record.Content);
        Assert.Empty(keys.Registered);
        Assert.True(Send(record, Keyboard.PreviewKeyUpEvent, Key.F13));
        Assert.Equal(new HotkeyGesture(ModifierKeys.None, Key.F13), Assert.Single(keys.Registered).Value);

        StudioViewChecks.Layout(panel, 420, 500);
        var clear = StudioViewChecks.Descendants(panel).OfType<Button>().Last(button => ReferenceEquals(button.DataContext, row));
        Assert.Equal(Visibility.Visible, clear.Visibility);
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(keys.Registered);
        Assert.Equal("Not set", record.Content);
        model.Dispose();
        File.Delete(path);
    }
}
