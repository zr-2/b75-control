using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed partial class MainWindow : Window
{
    private enum Page { Lighting, Keymap, Macros, Settings, Profiles }
    private readonly SemaphoreSlim deviceGate = new(1, 1);
    private readonly List<Control> hardwareControls = [];
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TextBlock heading = Text("Lighting", 30, Palette.Text, FontWeights.SemiBold);
    private readonly TextBlock connection = Text("Looking for keyboard", 13, Palette.Amber, FontWeights.SemiBold);
    private readonly TextBlock identifier = Text("Wired USB", 12, Palette.Muted);
    private readonly TextBlock profileLabel = Text("", 12, Palette.Muted);
    private readonly TextBlock status = Text("Connect the B75 Pro in wired mode.", 12, Palette.Muted);
    private readonly ContentControl pageContent = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button refresh = new() { Content = "Refresh", MinWidth = 85 };
    private readonly ScrollViewer scroller;
    private GearHub? board;
    private VolumeKnobInput? volumeInput;
    private KeyboardState? state;
    private Page currentPage;
    private Backdrop backdropKind = Backdrop.Mica;
    private bool busy;
    private bool closing;
    private bool isClosed;
    private string? failedDeviceMessage;

    public MainWindow()
    {
        Title = "B75 Control";
        Width = 1170;
        Height = 934;
        MinWidth = 760;
        MinHeight = 575;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable");
        Palette.Use(this, ForegroundProperty, Palette.Text);
        Background = Brushes.Transparent;
        UseLayoutRounding = true;

        var shell = new Grid { Background = Brushes.Transparent };
        var navigationColumn = new ColumnDefinition { Width = new GridLength(181) };
        shell.ColumnDefinitions.Add(navigationColumn);
        shell.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        shell.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        shell.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Content = shell;
        shell.Children.Add(BuildNavigationPane());

        var workspace = Stack(margin: new Thickness(22, 16, 24, 14));
        workspace.MaxWidth = 1240;
        Add(workspace, BuildHeader());
        Add(workspace, BuildStage(), 11);
        Add(workspace, pageContent, 12);

        scroller = new ScrollViewer
        {
            Background = Brushes.Transparent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = workspace
        };
        Grid.SetColumn(scroller, 1);
        shell.Children.Add(scroller);

        var footer = BuildFooter();
        Grid.SetRow(footer, 1);
        Grid.SetColumnSpan(footer, 2);
        shell.Children.Add(footer);

        SizeChanged += (_, args) =>
        {
            bool compact = args.NewSize.Width < 980;
            navigationColumn.Width = new GridLength(compact ? 63 : 181);
            SetNavigationCompact(compact);
            UpdateProfileBadge();
        };

        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                source.AddHook(WindowMessage);
                volumeInput = new VolumeKnobInput(source.Handle, detents =>
                {
                    if (state is not null) keyboardView?.TurnDial(detents);
                });
            }
            Glass.Apply(this, backdropKind);
        };
        SystemParameters.StaticPropertyChanged += SystemParametersChanged;
        poll.Tick += async (_, _) => await Poll();
        Loaded += async (_, _) =>
        {
            BuildPage();
            poll.Start();
            await Poll();
        };
        PreviewKeyDown += (_, e) => HandleKeyboard(e, true);
        PreviewKeyUp += (_, e) => HandleKeyboard(e, false);
        Activated += (_, _) => keyboardView?.SetInteractionActive(true);
        Deactivated += (_, _) =>
        {
            keyboardView?.SetInteractionActive(false);
            StopRecording();
        };
        Closing += HandleClosing;
        Closed += (_, _) =>
        {
            isClosed = true;
            poll.Stop();
            StopLightingTimers();
            keyboardView?.StopFrames();
            volumeInput?.Dispose();
            SystemParameters.StaticPropertyChanged -= SystemParametersChanged;
            if (deviceGate.Wait(0))
            {
                board?.Dispose();
                board = null;
                deviceGate.Release();
            }
        };
    }

    private IntPtr WindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == VolumeKnobInput.Input) volumeInput?.Read(lParam);
        if (message == VolumeKnobInput.DeviceChange) volumeInput?.Forget(lParam);
        if (message is 0x001A or 0x031A or 0x031E or 0x0320)
            _ = Dispatcher.InvokeAsync(() => { if (!isClosed) Glass.Apply(this, backdropKind); }, DispatcherPriority.ApplicationIdle);
        return IntPtr.Zero;
    }

    private void SystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            _ = Dispatcher.InvokeAsync(() => Glass.Apply(this, backdropKind));
        if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            _ = Dispatcher.InvokeAsync(() => keyboardView?.BeginFrames());
    }

    private void BuildPage(bool animate = false)
    {
        StopLightingTimers();
        hardwareControls.Clear();
        backlightControl = null;
        keySelectionChanged = null;
        paintSelectionChanged = null;
        profileRail = null;
        navigationRail.Select((int)currentPage);
        heading.Text = currentPage == Page.Settings ? "Device settings" : currentPage.ToString();
        EnsureKeyboard();
        var panel = currentPage switch
        {
            Page.Lighting => BuildLighting(),
            Page.Keymap => BuildKeymap(),
            Page.Macros => BuildMacros(),
            Page.Settings => BuildSettings(),
            _ => BuildProfiles()
        };
        pageContent.Content = panel;
        if (animate && panel is FrameworkElement element) StudioMotion.Reveal(element);
        UpdateStage();
        UpdateControls();
    }

    private async Task Poll()
    {
        if (busy || isClosed || !deviceGate.Wait(0)) return;
        try
        {
            var before = board;
            var observation = await Task.Run(() =>
            {
                var paths = WindowsHid.FindWiredPaths();
                if (before is not null && paths.Contains(before.Path, StringComparer.OrdinalIgnoreCase))
                    return (Device: before, State: (KeyboardState?)null);
                var found = WindowsHid.Connect(paths);
                try { return (Device: found, State: found?.ReadState()); }
                catch { found?.Dispose(); throw; }
            });
            if (isClosed)
            {
                if (observation.Device != before) observation.Device?.Dispose();
                board?.Dispose();
                return;
            }
            if (observation.Device == before)
            {
                if (before is null && failedDeviceMessage is not null)
                {
                    failedDeviceMessage = null;
                    SetStatus("Connect the B75 Pro in wired mode.");
                }
                return;
            }
            before?.Dispose();
            board = observation.Device;
            failedDeviceMessage = null;
            if (observation.State is { } next)
            {
                ApplyState(next);
                SetStatus("Keyboard settings loaded.");
                if (currentPage == Page.Macros) _ = Dispatcher.InvokeAsync(() => _ = LoadMacro());
            }
            else
                Disconnect("Keyboard disconnected. Reconnect it in wired mode.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            board?.Dispose();
            board = null;
            if (failedDeviceMessage != error.Message)
            {
                failedDeviceMessage = error.Message;
                Disconnect(error.Message, error: true);
            }
        }
        finally { deviceGate.Release(); }
    }

    private async Task<bool> Work<T>(string label, Func<GearHub, T> operation, Action<T> completed)
    {
        if (busy || closing || board is null) return false;
        var expected = board;
        busy = true;
        UpdateControls();
        SetStatus(label);
        await deviceGate.WaitAsync();
        try
        {
            if (board != expected) throw new InvalidOperationException("The keyboard connection changed. Try again.");
            var result = await Task.Run(() => operation(expected));
            completed(result);
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            if (error is IOException { InnerException: System.ComponentModel.Win32Exception })
            {
                board?.Dispose();
                board = null;
                Disconnect("The USB configuration interface stopped responding. Reconnect the keyboard in wired mode.", error: true);
            }
            else
                SetStatus(error.Message, Palette.Error);
            return false;
        }
        finally
        {
            deviceGate.Release();
            busy = false;
            if (closing) Close();
            else UpdateControls();
        }
    }

    private void ApplyState(KeyboardState next, bool rebuild = true)
    {
        state = next;
        lighting = next.Lighting;
        textColor = next.Lighting.Color;
        settingsDraft = next.Settings;
        keyDraft = null;
        connection.Text = "Connected via USB";
        Palette.Use(connection, TextBlock.ForegroundProperty, Palette.Green);
        identifier.Text = $"3151:4015  •  FW {next.Identity.FirmwareRevision:X4}";
        profileLabel.Text = $"Profile {next.Profile + 1}";
        UpdateProfileBadge();
        if (rebuild) BuildPage();
        else
        {
            UpdateStage();
            UpdateControls();
        }
    }

    private void Disconnect(string message, bool error = false)
    {
        state = null;
        macro = null;
        savedMacro = null;
        activePattern = null;
        Array.Clear(pattern);
        patternEdited = false;
        settingsDraft = null;
        keyDraft = null;
        keyboardView?.ClearSelection();
        connection.Text = "Keyboard disconnected";
        Palette.Use(connection, TextBlock.ForegroundProperty, Palette.Amber);
        identifier.Text = "Connect in wired mode";
        profileLabel.Text = "";
        UpdateProfileBadge();
        BuildPage();
        SetStatus(message, error ? Palette.Error : Palette.Muted);
    }

    private void HandleClosing(object? sender, CancelEventArgs e)
    {
        if (!busy) return;
        e.Cancel = true;
        closing = true;
        SetStatus("Closing after the keyboard operation finishes.");
    }

    private void UpdateControls()
    {
        bool connected = board is not null && !busy && !closing;
        refresh.IsEnabled = connected;
        if (profileRail is not null) profileRail.IsEnabled = connected;
        foreach (var control in hardwareControls) control.IsEnabled = connected;
        UpdateDraftIndicator();
    }

    private void SetStatus(string message, Brush? brush = null)
    {
        status.Text = message;
        Palette.Use(status, TextBlock.ForegroundProperty, brush ?? Palette.Muted);
        bool saved = message.Contains(" saved", StringComparison.OrdinalIgnoreCase);
        statusMark.Text = saved ? "✓" : busy ? "·" : "•";
        Palette.Use(statusMark, TextBlock.ForegroundProperty, saved ? Palette.Green : brush ?? Palette.Muted);
        if (saved) StudioMotion.Reveal(statusMark);
        UpdateDraftIndicator();
    }

    private Button ActionButton(string content, RoutedEventHandler action, bool hardware = false, bool primary = false)
    {
        var button = new Button { Content = content, MinHeight = 34, Padding = new Thickness(12, 4, 12, 4) };
        if (primary)
        {
            button.SetResourceReference(StyleProperty, "AccentButtonStyle");
        }
        if (hardware) hardwareControls.Add(button);
        button.Click += action;
        return button;
    }

    private static StackPanel Stack(bool horizontal = false, Thickness? margin = null) =>
        new() { Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical, Margin = margin ?? new Thickness() };

    private static TextBlock Text(string content, double size, Brush brush, FontWeight? weight = null)
    {
        var text = new TextBlock
        {
            Text = content, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap
        };
        Palette.Use(text, TextBlock.ForegroundProperty, brush);
        return text;
    }

    private static TextBlock Glyph(string glyph, double size, Brush brush)
    {
        var text = Text(glyph, size, brush);
        text.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        text.VerticalAlignment = VerticalAlignment.Center;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        return text;
    }

    private static Border Card(UIElement content, Thickness? Padding = null, bool muted = false)
    {
        var card = new Border
        {
            Child = content, Padding = Padding ?? new Thickness(15),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8)
        };
        Palette.Use(card, Border.BackgroundProperty, muted ? Palette.SurfaceDark : Palette.Surface);
        Palette.Use(card, Border.BorderBrushProperty, Palette.Border);
        return card;
    }

    private static void Add(StackPanel stack, UIElement body, double gap = 0)
    {
        if (body is FrameworkElement element && gap != 0) element.Margin = new Thickness(0, gap, 0, 0);
        stack.Children.Add(body);
    }

    private static StackPanel Section(string title)
    {
        var panel = Stack();
        panel.Children.Add(Text(title, 17, Palette.Text, FontWeights.SemiBold));
        return panel;
    }

    private static Grid Columns(UIElement left, UIElement right)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(13) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(left);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    private static FrameworkElement Field(string label, Control control)
    {
        var panel = Stack();
        var caption = Text(label, 12, Palette.Muted);
        if (control is Slider slider)
        {
            StudioControls.StyleSlider(slider);
            var row = new DockPanel();
            var readout = Text("", 11.5, Palette.Text);
            readout.FontFamily = StudioControls.Monospace;
            DockPanel.SetDock(readout, Dock.Right);
            row.Children.Add(readout);
            row.Children.Add(caption);
            panel.Children.Add(row);
            void Update() => readout.Text = slider.Minimum == 0 && slider.Maximum == 1
                ? $"{slider.Value:P0}" : $"{slider.Value:0}";
            slider.ValueChanged += (_, _) => Update();
            Update();
        }
        else panel.Children.Add(caption);
        AutomationProperties.SetName(control, label);
        Add(panel, control, 4);
        return panel;
    }
}
