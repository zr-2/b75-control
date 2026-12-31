using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed record LayoutKey(double[] Rect, string Label, byte? Slot)
{
    public Rect Bounds => new(Rect[0], Rect[1], Rect[2], Rect[3]);
}

internal sealed record KeyboardLayout(LayoutKey[] Keys, byte?[] Knob, double KnobX)
{
    private static readonly Dictionary<uint, KeyboardLayout> Layouts = [];

    public static KeyboardLayout For(uint model)
    {
        model = model is 1887 or 1888 ? model : 1882;
        if (Layouts.TryGetValue(model, out var existing)) return existing;
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Layout.{model}.json");
        return Layouts[model] = JsonSerializer.Deserialize<KeyboardLayout>(resource!, ProfileFiles.Format)
            ?? throw new InvalidOperationException("Keyboard layout resource is empty.");
    }
}

internal sealed class KeyboardView : Viewbox
{
    private const double DragDistance = 7;
    private readonly Canvas canvas = new() { Width = 800, Height = 310, Background = Brushes.Transparent };
    private readonly Dictionary<byte, StudioKey> slots = [];
    private readonly List<StudioKey> caps = [];
    private readonly Dictionary<byte, StudioKey> held = [];
    private readonly HashSet<byte> selection = [];
    private readonly Border ring = new()
    {
        BorderBrush = Palette.Make(0xD5C9D9EF), BorderThickness = new Thickness(1.1),
        CornerRadius = new CornerRadius(6), IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly Border marquee = new()
    {
        Background = Palette.Make(0x275DA2EF), BorderBrush = Palette.Make(0xB58EBEFF),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
        IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly Stopwatch time = Stopwatch.StartNew();
    private Lighting lighting = Lighting.Default;
    private Rgb[]? pattern;
    private KeyAction[]? keymap;
    private KeyAction[]? inherited;
    private KeyAction[]? inputKeymap;
    private KeyAction[]? inputFallback;
    private readonly Rect dial;
    private readonly StudioDial knob = new() { ToolTip = "Rotary knob" };
    private Rect? ringPosition;
    private Point? dragOrigin;
    private HashSet<byte>? dragBaseline;
    private byte? anchor;
    private bool lasso;
    private bool subscribed;
    private bool previewActive = true;
    private double previousFrame;
    private double lastActiveFrame;
    private double reactionTime = double.NegativeInfinity;
    private Point reactionPosition;
    public KeyboardLayout Layout { get; }

    public KeyboardView(KeyboardLayout layout)
    {
        Layout = layout;
        Stretch = Stretch.Uniform;
        MaxHeight = 305;
        MaxWidth = 1040;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        foreach (var key in layout.Keys)
        {
            var cap = new StudioKey(key);
            var frame = Frame(key);
            AutomationProperties.SetName(cap, key.Label);
            Place(cap, frame);
            canvas.Children.Add(cap);
            caps.Add(cap);

            if (key.Slot is byte slot)
            {
                slots.Add(slot, cap);
                cap.Click += (_, _) =>
                {
                    if (CanSelect) Pick(slot, Keyboard.Modifiers);
                    React(frame);
                };
            }
        }

        dial = new Rect(layout.KnobX - 22 + 13, 7, 44, 44);
        AutomationProperties.SetName(knob, "Rotary knob");
        Place(knob, dial);
        knob.Click += (_, _) => KnobSelected?.Invoke();
        canvas.Children.Add(knob);
        canvas.Children.Add(ring);
        canvas.Children.Add(marquee);
        canvas.PreviewMouseLeftButtonDown += StartDrag;
        canvas.PreviewMouseMove += UpdateDrag;
        canvas.PreviewMouseLeftButtonUp += EndDrag;
        canvas.MouseLeave += (_, _) =>
        {
            if (!lasso && Mouse.LeftButton != MouseButtonState.Pressed) CancelDrag();
        };
        canvas.LostMouseCapture += (_, e) =>
        {
            if (lasso && e.OriginalSource == canvas && !canvas.IsMouseCaptured) CancelDrag();
        };
        Child = canvas;
        Loaded += (_, _) => BeginFrames();
        Unloaded += (_, _) => StopFrames();
        IsVisibleChanged += (_, _) => { if (IsVisible) BeginFrames(); else StopFrames(); };
    }

    public event Action<byte?>? SelectionChanged;
    public event Action? KnobSelected;
    public IReadOnlyCollection<byte> Selected => selection;
    public bool CanSelect { get; set; }

    public void TurnDial(int detents) => knob.Turn(detents);

    public void SelectOnly(byte slot)
    {
        anchor = slot;
        SetSelection([slot], null);
    }

    public void ClearSelection()
    {
        anchor = null;
        SetSelection([], null);
    }

    public void SelectRow()
    {
        if (anchor is not byte slot || !slots.TryGetValue(slot, out var cap)) return;
        double row = cap.Key.Bounds.Top;
        SetSelection(slots.Where(pair => Math.Abs(pair.Value.Key.Bounds.Top - row) < 12).Select(pair => pair.Key), null);
    }

    public void SetPreview(Lighting light, Rgb[]? colors, KeyAction[]? legends,
        KeyAction[]? inheritedLegends, KeyAction[]? liveMap, KeyAction[]? fallback)
    {
        lighting = light;
        pattern = colors;
        bool labelsChanged = keymap != legends || inherited != inheritedLegends;
        keymap = legends;
        inherited = inheritedLegends;
        inputKeymap = liveMap;
        inputFallback = fallback;
        if (labelsChanged)
        {
            foreach (var cap in caps)
            {
                var action = ActionAt(cap.Key.Slot, keymap, inherited);
                cap.Legend = action is KeyAction binding ? KeyCatalog.Label(binding, compact: true) : cap.Key.Label;
                AutomationProperties.SetName(cap, action is KeyAction
                    ? cap.Key.Label + " · " + cap.Legend : cap.Key.Label);
                cap.ToolTip = action is KeyAction ? KeyCatalog.Label(action.Value) : cap.Key.Label;
            }
        }
        BeginFrames();
    }

    public void SetInteractionActive(bool active)
    {
        previewActive = active;
        if (!active)
        {
            foreach (var cap in held.Values) cap.PhysicalDown = false;
            held.Clear();
            CancelDrag();
        }
        BeginFrames();
    }

    public void PhysicalKey(byte usage, bool down)
    {
        if (!down)
        {
            if (!held.Remove(usage, out var released)) return;
            released.PhysicalDown = false;
            BeginFrames();
            return;
        }
        if (held.ContainsKey(usage)) return;
        var nativeLabel = KeyCatalog.Label(new KeyAction(0, 0, usage, 0), compact: true);
        var candidates = caps.Where(cap => cap.Key.Slot.HasValue && ActionAt(cap.Key.Slot, inputKeymap, inputFallback)
            is { Type: 0, Parameter: 0, Extra: 0 } binding && binding.Usage == usage).ToArray();
        var target = candidates.FirstOrDefault(s => MatchLegend(s.Key.Label, nativeLabel))
            ?? candidates.FirstOrDefault()
            ?? (inputKeymap is null ? caps.FirstOrDefault(s => MatchLegend(s.Key.Label, nativeLabel)) : null);
        if (target is null) return;
        held[usage] = target;
        target.PhysicalDown = true;
        React(Frame(target.Key));
    }

    private static bool MatchLegend(string legend, string name) =>
        legend.Equals(name, StringComparison.OrdinalIgnoreCase) ||
        (name.Length == 1 && legend.Length == 2 && legend.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    private static KeyAction? ActionAt(byte? slot, KeyAction[]? primary, KeyAction[]? fallback)
    {
        if (slot is not byte index || primary is null) return null;
        return primary[index] == default && fallback is not null ? fallback[index] : primary[index];
    }

    private void Pick(byte slot, ModifierKeys modifiers)
    {
        bool extend = modifiers.HasFlag(ModifierKeys.Shift);
        bool additive = modifiers.HasFlag(ModifierKeys.Control);
        if (extend && anchor is byte previous && slots.TryGetValue(previous, out var start))
        {
            var bounds = Rect.Union(Frame(start.Key), Frame(slots[slot].Key));
            SetSelection((additive ? selection.AsEnumerable() : [])
                .Concat(slots.Where(pair => bounds.IntersectsWith(Frame(pair.Value.Key))).Select(pair => pair.Key)), null);
        }
        else if (additive)
        {
            anchor = slot;
            SetSelection(selection.Contains(slot) ? selection.Where(value => value != slot) : selection.Append(slot), null);
        }
        else
        {
            anchor = slot;
            SetSelection([slot], slot);
        }
    }

    private void SetSelection(IEnumerable<byte> next, byte? plainClick)
    {
        var selected = next.ToHashSet();
        if (selected.SetEquals(selection) && plainClick is null) return;
        selection.Clear();
        selection.UnionWith(selected);
        BeginFrames();
        SelectionChanged?.Invoke(plainClick);
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (!CanSelect) return;
        var point = e.GetPosition(canvas);
        if (dial.Contains(point)) return;
        dragOrigin = point;
        dragBaseline = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? new HashSet<byte>(selection) : [];
    }

    private void UpdateDrag(object sender, MouseEventArgs e)
    {
        if (dragOrigin is not Point from || e.LeftButton != MouseButtonState.Pressed) return;
        var to = e.GetPosition(canvas);
        if (!lasso)
        {
            if ((to - from).Length < DragDistance) return;
            lasso = true;
            canvas.CaptureMouse();
            marquee.Visibility = Visibility.Visible;
        }
        var bounds = new Rect(from, to);
        Place(marquee, bounds);
        var hits = slots.Where(pair => bounds.Contains(Center(Frame(pair.Value.Key)))).Select(pair => pair.Key).ToArray();
        if (hits.Length > 0) anchor = hits[0];
        SetSelection(dragBaseline!.Concat(hits), null);
        e.Handled = true;
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (lasso) e.Handled = true;
        CancelDrag();
    }

    private void CancelDrag()
    {
        dragOrigin = null;
        lasso = false;
        marquee.Visibility = Visibility.Collapsed;
        if (canvas.IsMouseCaptured) canvas.ReleaseMouseCapture();
    }

    private void React(Rect cap)
    {
        reactionTime = time.Elapsed.TotalSeconds;
        reactionPosition = Center(cap);
        BeginFrames();
    }

    public void BeginFrames()
    {
        if (subscribed || !IsLoaded || !IsVisible) return;
        previousFrame = time.Elapsed.TotalSeconds;
        subscribed = true;
        CompositionTarget.Rendering += Tick;
    }

    public void StopFrames()
    {
        if (!subscribed) return;
        subscribed = false;
        CompositionTarget.Rendering -= Tick;
    }

    private void Tick(object? sender, EventArgs e)
    {
        double now = time.Elapsed.TotalSeconds;
        double elapsed = Math.Clamp(now - previousFrame, 0.001, 0.043);
        previousFrame = now;
        bool motion = StudioMotion.Enabled;
        bool animated = motion && previewActive && lighting.Enabled && lighting.Brightness > 0 &&
            lighting.Effect is not (1 or Lighting.PerKey) &&
            (lighting.Effect is not (5 or 8) || now - reactionTime < 1.25);
        if (previewActive) lastActiveFrame = now;
        double phaseTime = motion ? lastActiveFrame : 0;
        bool more = animated;

        foreach (var cap in caps)
        {
            var color = PreviewColor(cap.Key, phaseTime);
            bool selected = CanSelect && cap.Key.Slot is byte slot && selection.Contains(slot);
            if (cap.FrameStep(color, selected, elapsed, motion)) more = true;
        }

        if (CanSelect && selection.Count == 1 && slots.TryGetValue(selection.First(), out var single))
        {
            var target = Frame(single.Key);
            target.Inflate(2.1, 2.1);
            var prior = ringPosition ?? target;
            double blend = motion ? 1 - Math.Exp(-elapsed * 22) : 1;
            var next = new Rect(
                prior.X + (target.X - prior.X) * blend,
                prior.Y + (target.Y - prior.Y) * blend,
                prior.Width + (target.Width - prior.Width) * blend,
                prior.Height + (target.Height - prior.Height) * blend);
            bool close = (next.TopLeft - target.TopLeft).Length +
                Math.Abs(next.Width - target.Width) + Math.Abs(next.Height - target.Height) < 0.2;
            ringPosition = close ? target : next;
            Place(ring, ringPosition.Value);
            ring.Visibility = Visibility.Visible;
            more |= !close;
        }
        else
        {
            ring.Visibility = Visibility.Collapsed;
            if (selection.Count != 1) ringPosition = null;
        }

        if (!more) StopFrames();
    }

    private Rgb PreviewColor(LayoutKey key, double now)
    {
        if (!lighting.Enabled || lighting.Brightness == 0) return default;
        double brightness = 0.18 + lighting.Brightness * 0.205;
        if (lighting.Effect == Lighting.PerKey)
            return key.Slot is byte slot && pattern is not null ? Scale(pattern[slot], brightness) : default;

        double progress = lighting.Direction switch
        {
            1 => -key.Rect[0] / 774,
            2 => key.Rect[1] / 300,
            3 => -key.Rect[1] / 300,
            _ => key.Rect[0] / 774
        };
        double clock = now * (0.12 + lighting.Speed * 0.105);
        var color = lighting.Rainbow || lighting.Effect == 3
            ? ColorWheel.FromHsv(clock + (lighting.Effect == 3 ? 0 : progress * 0.72), 0.77, 1)
            : lighting.Color;
        double t = now - reactionTime;
        double distance = (Center(Frame(key)) - reactionPosition).Length;
        double amount = lighting.Effect switch
        {
            1 or 3 => 1,
            2 => 0.28 + 0.72 * (0.5 + 0.5 * Math.Cos(clock * Math.Tau)),
            5 => 0.20 + (t is >= 0 and < 1.2 ? 0.80 * Math.Exp(-Math.Pow((distance - t * 630) / 85, 2)) * (1 - t / 1.2) : 0),
            8 => 0.33 + (t is >= 0 and < 1.15 ? 0.67 * Math.Exp(-distance / 70 - t * 3.4) : 0),
            _ => 0.54 + 0.46 * Math.Cos((clock - progress) * Math.Tau)
        };
        return Scale(color, brightness * amount);
    }

    private static Rgb Scale(Rgb color, double amount) => new(
        (byte)Math.Round(color.R * amount), (byte)Math.Round(color.G * amount), (byte)Math.Round(color.B * amount));

    private static Rect Frame(LayoutKey key) { var area = key.Bounds; area.Offset(13, 6); return area; }
    private static Point Center(Rect area) => new(area.X + area.Width / 2, area.Y + area.Height / 2);

    private static void Place(FrameworkElement element, Rect frame)
    {
        Canvas.SetLeft(element, frame.X);
        Canvas.SetTop(element, frame.Y);
        element.Width = frame.Width;
        element.Height = frame.Height;
    }

    private sealed class StudioKey : Button
    {
        private static readonly Brush Shell = Palette.Make(0xFF101217);
        private static readonly Brush Face = Gradient(0xFF2A2D35, 0xFF20232B);
        private static readonly Brush FaceHover = Gradient(0xFF363B45, 0xFF292D37);
        private static readonly Pen Edge = new(Palette.Make(0xFF474B55), 0.7);
        private static readonly Pen TopEdge = new(Palette.Make(0x29FFFFFF), 0.8);
        private static readonly Typeface Font = new(new FontFamily("Segoe UI Variable"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        private static readonly ControlTemplate TemplateBody = new(typeof(Button));
        private double press;
        private double velocity;
        private double red, green, blue;
        private double selection;
        private string legend;
        private FormattedText? glyph;
        private Color glowColor;
        private SolidColorBrush glow = Brushes.Transparent;

        static StudioKey()
        {
            Edge.Freeze();
            TopEdge.Freeze();
        }

        public StudioKey(LayoutKey key)
        {
            Key = key;
            legend = key.Label;
            Content = key.Label;
            Background = Brushes.Transparent;
            Template = TemplateBody;
            Padding = new Thickness(0);
            IsTabStop = key.Slot.HasValue;
            if (key.Slot.HasValue) Cursor = Cursors.Hand;
            IsMouseDirectlyOverChanged += (_, _) => InvalidateVisual();
            IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
            IsPressedChanged();
        }

        public LayoutKey Key { get; }
        public bool PhysicalDown { get; set; }
        public string Legend
        {
            get => legend;
            set
            {
                if (value == legend) return;
                legend = value;
                glyph = null;
                InvalidateVisual();
            }
        }

        private void IsPressedChanged()
        {
            PreviewMouseLeftButtonDown += (_, _) => Wake();
            PreviewMouseLeftButtonUp += (_, _) => Wake();
            LostMouseCapture += (_, _) => Wake();
            PreviewKeyDown += (_, _) => Wake();
            PreviewKeyUp += (_, _) => Wake();
        }

        private void Wake()
        {
            if (VisualTreeHelper.GetParent(this) is Canvas parent && VisualTreeHelper.GetParent(parent) is { } visual)
            {
                while (visual is not KeyboardView && VisualTreeHelper.GetParent(visual) is DependencyObject ancestor)
                    visual = ancestor;
                if (visual is KeyboardView keyboard) keyboard.BeginFrames();
            }
        }

        public bool FrameStep(Rgb target, bool selected, double elapsed, bool motion)
        {
            double desiredPress = IsPressed || PhysicalDown ? 1 : 0;
            double prior = press;
            if (motion)
            {
                int steps = (int)Math.Ceiling(elapsed * 240);
                double step = elapsed / steps;
                for (int i = 0; i < steps; i++)
                {
                    velocity += (500 * (desiredPress - press) - 30 * velocity) * step;
                    press += velocity * step;
                }
            }
            else
            {
                press = desiredPress;
                velocity = 0;
            }
            bool moving = Math.Abs(desiredPress - press) > 0.001 || Math.Abs(velocity) > 0.03;
            if (!moving) { press = desiredPress; velocity = 0; }

            double blend = motion ? 1 - Math.Exp(-elapsed * 20) : 1;
            red += (target.R - red) * blend;
            green += (target.G - green) * blend;
            blue += (target.B - blue) * blend;
            var color = Color.FromRgb((byte)Math.Round(red), (byte)Math.Round(green), (byte)Math.Round(blue));
            if (color != glowColor)
            {
                glowColor = color;
                glow = new SolidColorBrush(color);
                glow.Freeze();
                InvalidateVisual();
            }
            double priorSelection = selection;
            selection += ((selected ? 1 : 0) - selection) * blend;
            if (Math.Abs(selection - priorSelection) > 0.001 || Math.Abs(press - prior) > 0.0005) InvalidateVisual();
            return moving || Math.Abs(target.R - red) + Math.Abs(target.G - green) + Math.Abs(target.B - blue) > 0.7
                || Math.Abs((selected ? 1 : 0) - selection) > 0.004;
        }

        protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
            new Rect(0, 0, ActualWidth, ActualHeight).Contains(hitTestParameters.HitPoint)
                ? new PointHitTestResult(this, hitTestParameters.HitPoint) : null;

        protected override void OnRender(DrawingContext dc)
        {
            var full = new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2));
            var ground = full;
            ground.Inflate(1.5, 1);
            ground.Offset(0, 1.8);
            if (glowColor.R + glowColor.G + glowColor.B > 0)
            {
                dc.PushOpacity(0.15);
                var haze = ground;
                haze.Inflate(1.8, 1.8);
                dc.DrawRoundedRectangle(glow, null, haze, 7.5, 7.5);
                dc.Pop();
                dc.PushOpacity(0.57);
                dc.DrawRoundedRectangle(glow, null, ground, 6, 6);
                dc.Pop();
            }

            double push = Math.Clamp(press, 0, 1.12);
            var body = full;
            body.Inflate(-full.Width * 0.03 * push, -full.Height * 0.03 * push);
            body.Offset(0, 1.75 * push);
            dc.DrawRoundedRectangle(Shell, Edge, body, 5, 5);

            var surface = body;
            surface.Inflate(-2.5, -2.1);
            surface.Height = Math.Max(0, surface.Height - (2.3 - 0.9 * push));
            dc.DrawRoundedRectangle(IsMouseOver ? FaceHover : Face, TopEdge, surface, 3.7, 3.7);
            if (glowColor.R + glowColor.G + glowColor.B > 0)
            {
                dc.PushOpacity(0.11);
                dc.DrawRoundedRectangle(glow, null, surface, 3.7, 3.7);
                dc.Pop();
            }

            if (selection > 0.005 || IsKeyboardFocused)
            {
                dc.PushOpacity(IsKeyboardFocused ? 1 : 0.85 * selection);
                dc.DrawRoundedRectangle(null, new Pen(Palette.Accent, 1.15), body, 5, 5);
                dc.Pop();
            }

            glyph ??= new FormattedText(legend, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                Font, 10.5, Palette.KeyLegend, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(8, ActualWidth - 10),
                Trimming = TextTrimming.CharacterEllipsis,
                MaxLineCount = 1
            };
            dc.DrawText(glyph, new Point(surface.X + (surface.Width - glyph.Width) / 2,
                surface.Y + (surface.Height - glyph.Height) / 2 - 0.15));
        }

        private static Brush Gradient(uint top, uint bottom)
        {
            var brush = new LinearGradientBrush(Palette.Make(top).Color, Palette.Make(bottom).Color, 90);
            brush.Freeze();
            return brush;
        }
    }

    private sealed class StudioDial : Button
    {
        private static readonly DependencyProperty AngleProperty = DependencyProperty.Register(
            "Angle", typeof(double), typeof(StudioDial), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly Pen Knurl = new(Palette.Make(0xFF414652), 0.65);
        private double targetAngle;
        private double Angle => (double)GetValue(AngleProperty);

        public StudioDial()
        {
            Template = new ControlTemplate(typeof(Button));
            Cursor = Cursors.Hand;
        }

        protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
            new PointHitTestResult(this, hitTestParameters.HitPoint);

        public void Turn(int detents)
        {
            double from = Angle;
            targetAngle += 18 * detents;
            SetValue(AngleProperty, targetAngle);
            var animation = StudioMotion.Enabled ? StudioMotion.Ease(from, targetAngle, 155) : null;
            if (animation is not null) animation.FillBehavior = FillBehavior.Stop;
            BeginAnimation(AngleProperty, animation);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            dc.DrawEllipse(Palette.Make(0xFF14171D), new Pen(Palette.Make(0xFF515661), 0.9), center, 21, 21);
            dc.PushTransform(new RotateTransform(Angle, center.X, center.Y));
            for (int i = 0; i < 32; i++)
            {
                double angle = i * Math.Tau / 32;
                var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
                dc.DrawLine(Knurl, center + 18 * direction, center + 20 * direction);
            }
            dc.DrawEllipse(Palette.Make(0xFF292D36), new Pen(Palette.Make(0xFF4A505C), 0.8), center, 17.2, 17.2);
            dc.DrawLine(new Pen(IsMouseOver ? Palette.Text : Palette.Accent, 1.55),
                center + new Vector(0, -11), center + new Vector(0, -15));
            dc.Pop();
        }
    }
}
