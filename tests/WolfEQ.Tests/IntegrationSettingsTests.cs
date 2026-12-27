using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WolfEQ.ViewModels;
using WolfEQ.Views;
using Xunit;

namespace WolfEQ.Tests;

/// <summary>These tests create the one WPF Application. View models on other threads would pick up its brushes, so nothing may run beside them.</summary>
[CollectionDefinition("Wpf application", DisableParallelization = true)]
public sealed class WpfApplicationCollection;

[Collection("Wpf application")]
public sealed class IntegrationSettingsTests
{
    [Fact]
    public void IntegrationPanelRendersSlotCommandAndInstructions()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var model = new MainViewModel { IntegrationSlot = 3 };
                Assert.Equal("AmpUp Green", model.SelectedAccentColorOption.Name);
                Assert.Equal((Color)ColorConverter.ConvertFromString("#00E676"), ((SolidColorBrush)app.FindResource("WolfGreenBrush")).Color);
                var view = new SettingsPopover { DataContext = model, Height = 1000 };
                view.Measure(new Size(460, 1000));
                view.Arrange(new Rect(0, 0, 460, 1000));
                view.UpdateLayout();
                var integration = Descendants(view).OfType<Expander>().Single(e => Equals(e.Header, "Shortcuts"));
                integration.IsExpanded = true;
                view.UpdateLayout();
                var setup = Descendants(integration).OfType<Expander>().Single();
                setup.IsExpanded = true;
                view.UpdateLayout();
                var command = Descendants(integration).OfType<TextBox>().Single();
                Assert.Contains("--slot 3", command.Text);
                Assert.Contains(Descendants(integration).OfType<TextBlock>(), t => t.Text.Contains("System > Open"));
                Assert.Contains(Descendants(integration).OfType<Button>(), b => Equals(b.Content, "Save shortcut..."));
                var bitmap = new RenderTargetBitmap(460, 1000, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(AppContext.BaseDirectory, "integration-settings.png"));
                encoder.Save(output);
                integration.IsExpanded = false;
                var devices = Descendants(view).OfType<Expander>().Single(e => Equals(e.Header, "Your device"));
                devices.IsExpanded = true;
                model.UsbDevices.Clear();
                model.UsbDevices.Add(new UsbDeviceChoice(@"\\?\hid#vid_2972&pid_0120#test", "FiiO K13 R2R"));
                model.SelectedUsbDevice = model.UsbDevices[0];
                model.BluetoothDevices.Clear();
                model.BluetoothDevices.Add(new WolfEQ.Services.BleDeviceChoice(0xAABBCC112233, "FiiO K13 R2R", -48));
                model.SelectedBluetoothDevice = model.BluetoothDevices[0];
                view.UpdateLayout();
                Assert.DoesNotContain("hid#", model.SelectedUsbDevice.ToString());
                Assert.DoesNotContain("UsbDeviceChoice", model.SelectedUsbDevice.ToString());
                Assert.Contains(Descendants(devices).OfType<TextBlock>(), t => t.Text == model.SelectedUsbDevice.DisplayName);
                var deviceBitmap = new RenderTargetBitmap(460, 1000, 96, 96, PixelFormats.Pbgra32);
                deviceBitmap.Render(view);
                var deviceEncoder = new PngBitmapEncoder();
                deviceEncoder.Frames.Add(BitmapFrame.Create(deviceBitmap));
                using var deviceOutput = File.Create(Path.Combine(AppContext.BaseDirectory, "device-settings.png"));
                deviceEncoder.Save(deviceOutput);
                // Device controls moved from a Device tab into their own Sound section.
                var sound = Descendants(view).OfType<Expander>().Single(e => Equals(e.Header, "Sound"));
                sound.IsExpanded = true;
                view.UpdateLayout();
                Assert.Contains(Descendants(sound).OfType<TextBlock>(), t => t.Text == "Input");
                Assert.Contains(Descendants(sound).OfType<TextBlock>(), t => t.Text == "Volume");
                Assert.DoesNotContain(Descendants(sound).OfType<TextBlock>(), t => t.Text == "Volume limit");
                var controlsBitmap = new RenderTargetBitmap(460, 1000, 96, 96, PixelFormats.Pbgra32);
                controlsBitmap.Render(view);
                var controlsEncoder = new PngBitmapEncoder();
                controlsEncoder.Frames.Add(BitmapFrame.Create(controlsBitmap));
                using var controlsOutput = File.Create(Path.Combine(AppContext.BaseDirectory, "device-controls-settings.png"));
                controlsEncoder.Save(controlsOutput);
                VerifyStreamDeckWizard(model);
                VerifySetupWizard();
                VerifyTrayFlyout(model);
                BandControlsViewChecks.Verify(model);
                StudioViewChecks.Verify(model);
                SystemEqViewChecks.Verify();
                PresetDeleteViewChecks.Verify(model);
                HotkeyViewChecks.Verify();
                app.Shutdown();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Settings render timed out.");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void VerifyStreamDeckWizard(MainViewModel model)
    {
        var wizard = new StreamDeckSetupWizard(model);
        var next = (Button)wizard.FindName("NextButton");
        var back = (Button)wizard.FindName("BackButton");
        string[] steps = ["Step1", "Step2", "Step3", "Step4"];
        void AssertOnly(int index)
        {
            Assert.Equal(index, wizard.CurrentStep);
            for (var i = 0; i < steps.Length; i++)
                Assert.Equal(i == index ? Visibility.Visible : Visibility.Collapsed, ((FrameworkElement)wizard.FindName(steps[i])).Visibility);
        }

        AssertOnly(0);
        Assert.Equal(Visibility.Hidden, back.Visibility);
        // One key per USER slot, with the selected slot marked.
        Assert.Equal(model.DeviceUserPresets.Count, model.StreamDeckKeys.Count);
        model.SelectStreamDeckKey(3);
        Assert.Equal(3, model.SelectedStreamDeckKey!.Slot);
        Assert.Single(model.StreamDeckKeys, key => key.IsSelected);

        for (var i = 1; i < steps.Length; i++)
        {
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AssertOnly(i);
        }
        Assert.Equal("Finish", next.Content);
        back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertOnly(2);
        Assert.Equal("Next", next.Content);
        wizard.Close();
    }

    private static void VerifySetupWizard()
    {
        var model = new MainViewModel();
        model.SelectedDeviceProfile = WolfEQ.Models.FiioDeviceProfiles.K17R2R;
        var wizard = new SetupWizard(model);
        var next = (Button)wizard.FindName("NextButton");
        string[] steps = ["Step1", "Step2", "Step3", "Step4"];
        var root = (FrameworkElement)wizard.Content;
        for (var i = 0; i < steps.Length; i++)
        {
            Assert.Equal(i, wizard.CurrentStep);
            for (var other = 0; other < steps.Length; other++)
                Assert.Equal(other == i ? Visibility.Visible : Visibility.Collapsed, ((FrameworkElement)wizard.FindName(steps[other])).Visibility);
            if (i == 0) ((Button)wizard.FindName("ShowModelsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            root.Measure(new Size(692, 704));
            root.Arrange(new Rect(0, 0, 692, 704));
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap(692, 704, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(AppContext.BaseDirectory, $"setup-{i + 1}.png"));
            encoder.Save(output);
            if (i < steps.Length - 1) next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        Assert.Equal("Start tuning", next.Content);
        wizard.Close();
        Assert.False(model.ShouldOfferSetup);
    }

    private static void VerifyTrayFlyout(MainViewModel model)
    {
        var opened = false;
        var settingsOpened = false;
        var quit = false;
        var flyout = new TrayFlyout(model, () => opened = true, () => settingsOpened = true, () => quit = true);
        var content = (FrameworkElement)flyout.Content;
        // Render the complete surface independently of an unshown Window's native
        // client-area clip. Keep the same data and local control resources.
        flyout.Content = null;
        content.DataContext = flyout.DataContext;
        content.Resources = flyout.Resources;
        System.Windows.Documents.TextElement.SetFontFamily(content, flyout.FontFamily);
        System.Windows.Documents.TextElement.SetForeground(content, flyout.Foreground);
        content.Measure(new Size(368, 1200));
        content.Arrange(new Rect(0, 0, 368, content.DesiredSize.Height));
        content.UpdateLayout();
        var buttons = Descendants(content).OfType<Button>().ToArray();
        var slots = buttons.Where(b => b.Tag is int).ToArray();
        Assert.Equal(model.DeviceUserPresets.Count, slots.Length);
        model.EditorSession.NotifyEdit();
        Assert.All(slots, b => Assert.False(b.IsEnabled));
        model.EditorSession.NotifySavedToLibrary();
        Assert.All(slots, b => Assert.True(b.IsEnabled));
        Assert.Contains(Descendants(content).OfType<TextBlock>(), t => t.Text == model.AppVersionText);
        // Tray options stay reachable, tucked under a collapsed disclosure.
        var trayOptions = Descendants(content).OfType<System.Windows.Controls.Primitives.ToggleButton>().Single(t => t.Name == "TrayOptionsToggle");
        Assert.False(trayOptions.IsChecked == true);
        Assert.Contains(Descendants(content).OfType<CheckBox>(), c => Equals(c.Content, "Close to tray"));
        Assert.Contains(Descendants(content).OfType<CheckBox>(), c => Equals(c.Content, "Minimize to tray"));
        // The hint has its own row above the slot list (never overlapping it).
        model.EditorSession.NotifyEdit();
        content.Measure(new Size(368, 1200));
        content.Arrange(new Rect(0, 0, 368, content.DesiredSize.Height));
        content.UpdateLayout();
        var hint = Descendants(content).OfType<FrameworkElement>().Single(e => e.Name == "HintRow");
        Assert.Equal(Visibility.Visible, hint.Visibility);
        var hintBottom = hint.TransformToVisual(content).Transform(new Point(0, hint.ActualHeight)).Y;
        Assert.All(slots, b => Assert.True(b.TransformToVisual(content).Transform(new Point(0, 0)).Y >= hintBottom));
        model.EditorSession.NotifySavedToLibrary();

        // State notifications can invalidate the ScrollViewer measure after the
        // first arrange. Finish layout before capturing its complete surface.
        content.Measure(new Size(368, 1200));
        content.Arrange(new Rect(0, 0, 368, content.DesiredSize.Height));
        content.UpdateLayout();
        var bitmap = new RenderTargetBitmap(368, (int)Math.Ceiling(content.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(AppContext.BaseDirectory, "tray-flyout.png"))) encoder.Save(output);

        // Short work area with tray options open: the body scrolls, the footer stays pinned.
        trayOptions.IsChecked = true;
        content.Measure(new Size(368, 380));
        content.Arrange(new Rect(0, 0, 368, 380));
        content.UpdateLayout();
        var optionsPanel = Descendants(content).OfType<FrameworkElement>().Single(e => e.Name == "TrayOptionsPanel");
        Assert.Equal(Visibility.Visible, optionsPanel.Visibility);
        Assert.True(optionsPanel.ActualHeight > 0, "Tray options must have room when expanded.");
        var optionsBottom = optionsPanel.TransformToVisual(content).Transform(new Point(0, optionsPanel.ActualHeight)).Y;
        Assert.True(optionsBottom <= content.ActualHeight, "The footer must keep its full height; the body scrolls instead.");
        var shortBitmap = new RenderTargetBitmap(368, 380, 96, 96, PixelFormats.Pbgra32);
        shortBitmap.Render(content);
        var shortEncoder = new PngBitmapEncoder();
        shortEncoder.Frames.Add(BitmapFrame.Create(shortBitmap));
        using (var output = File.Create(Path.Combine(AppContext.BaseDirectory, "tray-flyout-short.png"))) shortEncoder.Save(output);
        trayOptions.IsChecked = false;
        Assert.Equal(Visibility.Collapsed, optionsPanel.Visibility);

        buttons.Single(b => AutomationProperties.GetName(b) == "Open editor").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        buttons.Single(b => AutomationProperties.GetName(b) == "Settings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        buttons.Single(b => AutomationProperties.GetName(b) == "Quit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(opened);
        Assert.True(settingsOpened);
        Assert.True(quit);
        flyout.Close();
        // Alt+F4 dismisses the reusable popup; final disposal must remain possible.
        flyout.DisposeFlyout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
