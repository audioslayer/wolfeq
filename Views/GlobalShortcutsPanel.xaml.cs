using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WolfEQ.Services;
using WolfEQ.ViewModels;

namespace WolfEQ.Views;

/// <summary>Settings › Shortcuts: one "press keys" button per global shortcut. DataContext is <see cref="HotkeysViewModel"/>.</summary>
public partial class GlobalShortcutsPanel : UserControl
{
    public GlobalShortcutsPanel()
    {
        InitializeComponent();
    }

    private HotkeysViewModel? Model => DataContext as HotkeysViewModel;

    private static HotkeyRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as HotkeyRow;

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (RowOf(sender) is not { } row) return;
        if (row.IsRecording) Model?.CancelRecording();
        else
        {
            ((Button)sender).Focus();
            Model?.BeginRecording(row);
        }
    }

    private void Record_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (RowOf(sender) is not { IsRecording: true }) return;
        var key = ActualKey(e);
        // Tab moves on as usual; losing focus then cancels the recording.
        if (key == Key.Tab) return;
        e.Handled = true;
        if (key == Key.Escape) Model?.CancelRecording();
        else if (!e.IsRepeat && !HotkeyGesture.IsModifier(key))
            Model?.Preview(new HotkeyGesture(e.KeyboardDevice.Modifiers, key));
    }

    private void Record_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        // Registering only once the key is up keeps the held key from running the new shortcut.
        if (RowOf(sender) is not { IsRecording: true, Pending: { } pending } || ActualKey(e) != pending.Key) return;
        e.Handled = true;
        Model?.Commit();
    }

    private void Record_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (RowOf(sender) is { IsRecording: true }) Model?.CancelRecording();
    }

    private void Panel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) Model?.CancelRecording();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (RowOf(sender) is not { } row) return;
        // The clear button disappears; keep keyboard focus in the same row.
        ((sender as FrameworkElement)?.Parent as Panel)?.Children.OfType<Button>().First().Focus();
        Model?.Clear(row);
    }

    /// <summary>Alt combinations arrive as Key.System, and an IME can hide the key it handled.</summary>
    private static Key ActualKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        var key => key
    };
}
