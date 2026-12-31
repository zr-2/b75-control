using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed partial class MainWindow
{
    private Lighting lighting = Lighting.Default;
    private Rgb textColor = Lighting.Default.Color;
    private Rgb paintColor = Lighting.Default.Color;
    private readonly Rgb[] pattern = new Rgb[GearHub.KeyCount];
    private Rgb[]? activePattern;
    private KeyboardView? keyboardView;
    private CheckBox? backlightControl;
    private bool liveSync = true;
    private DispatcherTimer? lightingCommit;
    private static readonly Rgb[] Swatches =
        [new(119,234,190), new(93,165,255), new(177,137,255), new(245,118,183),
         new(255,104,106), new(255,170,84), new(250,220,114), new(255,255,255)];

    private UIElement BuildLighting()
    {
        var effects = Section("Lighting mode");
        var color = Section("Color");
        var pair = Columns(Card(effects), Card(color));

        var selector = new ComboBox
        {
            ItemsSource = EffectInfo.All, DisplayMemberPath = nameof(EffectInfo.Name),
            SelectedItem = EffectInfo.All.FirstOrDefault(mode => mode.Id == lighting.Effect) ?? EffectInfo.All[0],
            MinWidth = 140
        };
        var backlight = new CheckBox { Content = "Backlight on", IsChecked = lighting.Enabled };
        backlightControl = backlight;
        hardwareControls.Add(backlight);
        var direction = new ComboBox { MinHeight = 30 };
        var directionField = Field("Direction", direction);
        var brightness = Level(lighting.Brightness);
        var speed = Level(lighting.Speed);
        var speedField = Field("Speed", speed);
        var rainbow = new CheckBox { Content = "Rainbow colors", IsChecked = lighting.Rainbow };
        var live = new CheckBox { Content = "Live sync", IsChecked = liveSync, VerticalAlignment = VerticalAlignment.Center };
        var effectActions = new WrapPanel();
        var apply = ActionButton("Apply lighting", async (_, _) => await ApplyLighting(), hardware: true, primary: true);
        apply.Margin = new Thickness(10, 0, 0, 0);
        effectActions.Children.Add(live);
        effectActions.Children.Add(apply);
        var paintActions = new WrapPanel();
        var paint = ActionButton("Paint selected", (_, _) => PaintSelection(keyboardView?.Selected ?? []));
        var fill = ActionButton("Fill all", (_, _) => PaintSelection(Enumerable.Range(0, GearHub.KeyCount).Select(i => (byte)i)));
        var clear = ActionButton("Clear colors", (_, _) =>
        {
            if (pattern.All(value => value == default)) return;
            Array.Clear(pattern);
            patternEdited = true;
            LightingChanged();
        });
        var upload = ActionButton("Save pattern to device", async (_, _) => await UploadPattern(), hardware: true, primary: true);
        foreach (var button in new[] { paint, fill, clear })
        {
            button.Margin = new Thickness(0, 0, 7, 5);
            paintActions.Children.Add(button);
        }
        paintSelectionChanged = () => paint.IsEnabled = keyboardView?.Selected.Count > 0;
        paintSelectionChanged();
        var paintSave = Stack();
        Add(paintSave, paintActions);
        upload.HorizontalAlignment = HorizontalAlignment.Left;
        Add(paintSave, upload, 4);

        Add(effects, Field("Onboard effect", selector), 10);
        Add(effects, backlight, 9);
        Add(effects, Field("Brightness", brightness), 8);
        Add(effects, speedField, 6);
        Add(effects, directionField, 6);
        Add(effects, rainbow, 6);
        Add(effects, effectActions, 12);
        Add(effects, paintSave, 11);

        var wheel = new ColorWheel();
        var value = new Slider { Minimum = 0, Maximum = 1, SmallChange = 0.02, LargeChange = 0.12 };
        var hex = new TextBox { MaxLength = 7, MinWidth = 102, FontFamily = StudioControls.Monospace };
        var swatchRow = new WrapPanel();
        var colorFields = Stack(margin: new Thickness(10, 7, 0, 0));
        colorFields.MinWidth = 114;
        Add(colorFields, Field("Hex", hex));
        Add(colorFields, Field("Value", value), 7);
        var colorRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Top };
        colorRow.Children.Add(wheel);
        colorRow.Children.Add(colorFields);
        Add(color, colorRow, 8);
        Add(color, swatchRow, 10);
        var paintInfo = Text("Click a key to paint it. Use Paint selected to color a group before saving.", 12, Palette.Muted);
        Add(color, paintInfo, 9);
        var currentColor = new Border
        {
            Height = 8, CornerRadius = new CornerRadius(4), BorderBrush = Palette.Border, BorderThickness = new Thickness(1)
        };
        Add(colorFields, currentColor, 8);
        var rgbValue = Text("", 11, Palette.Muted);
        rgbValue.FontFamily = StudioControls.Monospace;
        Add(colorFields, rgbValue, 6);

        bool synchronizing = false;
        bool IsPaint() => lighting.Effect == Lighting.PerKey;
        void ShowColor(Rgb selected)
        {
            synchronizing = true;
            wheel.SetColor(selected);
            value.Value = wheel.Value;
            hex.Text = selected.ToString();
            currentColor.Background = Brush(selected);
            rgbValue.Text = $"{selected.R,3} {selected.G,3} {selected.B,3} RGB";
            synchronizing = false;
        }
        void SetColor(Rgb selected, bool display)
        {
            if (IsPaint()) paintColor = selected;
            else { textColor = selected; lighting = lighting with { Color = selected }; }
            if (display) ShowColor(selected);
            LightingChanged();
        }
        void UpdateEffect()
        {
            var mode = (EffectInfo)selector.SelectedItem;
            synchronizing = true;
            direction.ItemsSource = mode.Directions;
            direction.SelectedIndex = mode.Directions.Length == 0 ? -1 : Math.Min(lighting.Direction, mode.Directions.Length - 1);
            directionField.Visibility = mode.Directions.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            speedField.Visibility = mode.Id is 1 or Lighting.PerKey ? Visibility.Collapsed : Visibility.Visible;
            rainbow.Visibility = mode.Id is 1 or 3 or Lighting.PerKey ? Visibility.Collapsed : Visibility.Visible;
            paintSave.Visibility = paintInfo.Visibility = IsPaint() ? Visibility.Visible : Visibility.Collapsed;
            effectActions.Visibility = IsPaint() ? Visibility.Collapsed : Visibility.Visible;
            synchronizing = false;
            ShowColor(IsPaint() ? paintColor : textColor);
        }

        foreach (var swatch in Swatches)
        {
            var button = ActionButton("", (_, _) => SetColor(swatch, true));
            button.Width = 26;
            button.MinWidth = 26;
            button.MinHeight = button.Height = 24;
            button.Padding = new Thickness(0);
            button.Background = Brush(swatch);
            button.ToolTip = swatch.ToString();
            System.Windows.Automation.AutomationProperties.SetName(button, swatch.ToString());
            button.Margin = new Thickness(0, 0, 5, 4);
            swatchRow.Children.Add(button);
        }
        selector.SelectionChanged += (_, _) =>
        {
            if (selector.SelectedItem is not EffectInfo mode) return;
            lighting = lighting with { Effect = mode.Id, Direction = 0, Color = textColor };
            if (mode.Id == Lighting.PerKey && activePattern is not null && pattern.All(p => p == default)) activePattern.CopyTo(pattern, 0);
            UpdateEffect();
            UpdateStage();
            LightingChanged();
        };
        direction.SelectionChanged += (_, _) =>
        {
            if (synchronizing || direction.SelectedIndex < 0) return;
            lighting = lighting with { Direction = (byte)direction.SelectedIndex };
            LightingChanged();
        };
        RoutedEventHandler updateBacklight = async (_, _) =>
        {
            bool enabled = backlight.IsChecked == true;
            if (enabled == lighting.Enabled) return;
            lighting = lighting with { Enabled = enabled };
            RenderKeyboard();
            if (!await Work("Updating the backlight…", device => device.SetBacklight(enabled), actual =>
            {
                if (state is not null) state = state with { Lighting = state.Lighting with { Enabled = actual } };
                SetStatus(actual ? "Backlight on." : "Backlight off.");
            }))
                lighting = lighting with { Enabled = state?.Lighting.Enabled ?? !enabled };
            if (backlightControl is not null) backlightControl.IsChecked = lighting.Enabled;
            LightingChanged();
        };
        backlight.Checked += updateBacklight;
        backlight.Unchecked += updateBacklight;
        RoutedEventHandler updateRainbow = (_, _) =>
        {
            lighting = lighting with { Rainbow = rainbow.IsChecked == true };
            LightingChanged();
        };
        rainbow.Checked += updateRainbow;
        rainbow.Unchecked += updateRainbow;
        brightness.ValueChanged += (_, _) => { lighting = lighting with { Brightness = (byte)brightness.Value }; LightingChanged(); };
        speed.ValueChanged += (_, _) => { lighting = lighting with { Speed = (byte)speed.Value }; LightingChanged(); };
        RoutedEventHandler updateLiveSync = (_, _) =>
        {
            liveSync = live.IsChecked == true;
            LightingChanged();
        };
        live.Checked += updateLiveSync;
        live.Unchecked += updateLiveSync;
        wheel.ColorChanged += selected =>
        {
            synchronizing = true;
            hex.Text = selected.ToString();
            currentColor.Background = Brush(selected);
            rgbValue.Text = $"{selected.R,3} {selected.G,3} {selected.B,3} RGB";
            synchronizing = false;
            SetColor(selected, false);
        };
        value.ValueChanged += (_, _) =>
        {
            if (synchronizing) return;
            wheel.Value = value.Value;
            var selected = wheel.CurrentColor;
            synchronizing = true;
            hex.Text = selected.ToString();
            currentColor.Background = Brush(selected);
            rgbValue.Text = $"{selected.R,3} {selected.G,3} {selected.B,3} RGB";
            synchronizing = false;
            SetColor(selected, false);
        };
        hex.TextChanged += (_, _) =>
        {
            if (synchronizing || !Rgb.TryParse(hex.Text, out var selected)) return;
            var before = hex.Text;
            SetColor(selected, true);
            synchronizing = true;
            hex.Text = before;
            hex.CaretIndex = hex.Text.Length;
            synchronizing = false;
        };
        hex.LostKeyboardFocus += (_, _) => ShowColor(IsPaint() ? paintColor : textColor);
        UpdateEffect();
        lightingCommit = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        lightingCommit.Tick += async (_, _) =>
        {
            if (busy || Mouse.LeftButton == MouseButtonState.Pressed) return;
            lightingCommit?.Stop();
            if (liveSync && lighting.Effect != Lighting.PerKey) await ApplyLighting();
        };
        LightingChanged();
        return pair;
    }

    private static Slider Level(byte initial) => new()
    {
        Minimum = 0, Maximum = 4, Value = initial, TickFrequency = 1, IsSnapToTickEnabled = true,
        SmallChange = 1, LargeChange = 1, AutoToolTipPlacement = AutoToolTipPlacement.TopLeft
    };

    private static SolidColorBrush Brush(Rgb color) => new(Color.FromRgb(color.R, color.G, color.B));

    private void LightingChanged()
    {
        RenderKeyboard();
        UpdateDraftIndicator();
        lightingCommit?.Stop();
        if (liveSync && currentPage == Page.Lighting && lighting.Effect != Lighting.PerKey &&
            state is not null && lighting != state.Lighting)
            lightingCommit?.Start();
    }

    private void PaintSelection(IEnumerable<byte> slots)
    {
        bool changed = false;
        foreach (var slot in slots)
        {
            if (pattern[slot] == paintColor) continue;
            pattern[slot] = paintColor;
            changed = true;
        }
        if (!changed) return;
        patternEdited = true;
        LightingChanged();
    }

    private void RenderKeyboard()
    {
        if (keyboardView is null) return;
        bool map = currentPage == Page.Keymap;
        bool function = map && functionLayer;
        var deviceMap = function ? state?.Function : state?.Base;
        var mapFallback = function ? state?.Base : null;
        var legends = map ? deviceMap : null;
        if (legends is not null && keyDraft is KeyAction action && keyboardView.Selected.Count > 0)
        {
            legends = (KeyAction[])legends.Clone();
            foreach (var slot in keyboardView.Selected) legends[slot] = action;
        }
        keyboardView.SetPreview(lighting,
            currentPage == Page.Lighting && lighting.Effect == Lighting.PerKey ? pattern : activePattern,
            legends, mapFallback, deviceMap, mapFallback);
    }

    private void StopLightingTimers()
    {
        lightingCommit?.Stop();
        lightingCommit = null;
    }

    private async Task ApplyLighting()
    {
        if (state is null || lighting == state.Lighting || lighting.Effect == Lighting.PerKey) return;
        var draft = lighting;
        if (await Work("Saving lighting…", device => device.SetLighting(draft), actual =>
        {
            if (state is not null) state = state with { Lighting = actual };
            if (lighting == draft) lighting = actual;
            RenderKeyboard();
            SetStatus("Lighting saved on the keyboard.");
        }) && lighting != state?.Lighting)
            LightingChanged();
    }

    private async Task UploadPattern()
    {
        var draft = (Rgb[])pattern.Clone();
        var parameters = lighting;
        await Work("Uploading per-key colors…", device => device.UploadPattern(draft, parameters), actual =>
        {
            activePattern = draft;
            patternEdited = !draft.SequenceEqual(pattern);
            if (state is not null) state = state with { Lighting = actual };
            if (lighting == parameters) lighting = actual;
            UpdateStage();
            SetStatus("Per-key pattern saved on the keyboard.");
        });
    }
}
