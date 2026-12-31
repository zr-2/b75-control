using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed class ColorWheel : FrameworkElement
{
    private const int Size = 144;
    private const double Radius = 68;
    private static readonly BitmapSource Gradient = BuildGradient();
    public event Action<Rgb>? ColorChanged;
    private double hue;
    private double saturation;
    private double value = 1;
    public double Value
    {
        get => value;
        set { this.value = Math.Clamp(value, 0, 1); InvalidateVisual(); }
    }

    public ColorWheel()
    {
        Width = Height = Size;
        Focusable = true;
        Cursor = Cursors.Cross;
        AutomationProperties.SetName(this, "Hue and saturation color wheel");
    }

    public Rgb CurrentColor => FromHsv(hue, saturation, value);

    public void SetColor(Rgb color)
    {
        double red = color.R / 255.0;
        double green = color.G / 255.0;
        double blue = color.B / 255.0;
        double maximum = Math.Max(red, Math.Max(green, blue));
        double delta = maximum - Math.Min(red, Math.Min(green, blue));
        value = maximum;
        saturation = maximum == 0 ? 0 : delta / maximum;
        if (delta > 0)
        {
            double sector = maximum == red ? (green - blue) / delta :
                maximum == green ? 2 + (blue - red) / delta : 4 + (red - green) / delta;
            hue = (sector + 6) % 6 / 6;
        }
        InvalidateVisual();
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.DrawImage(Gradient, new Rect(0, 0, Size, Size));
        var marker = new Point(Size / 2 + Radius * saturation * Math.Cos(hue * Math.Tau),
            Size / 2 + Radius * saturation * Math.Sin(hue * Math.Tau));
        var rgb = CurrentColor;
        drawingContext.DrawEllipse(new SolidColorBrush(Color.FromRgb(rgb.R, rgb.G, rgb.B)),
            new Pen(Brushes.White, 2), marker, 6, 6);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CaptureMouse();
        Select(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Select(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Left: hue = (hue + 0.99) % 1; break;
            case Key.Right: hue = (hue + 0.01) % 1; break;
            case Key.Up: saturation = Math.Min(1, saturation + 0.025); break;
            case Key.Down: saturation = Math.Max(0, saturation - 0.025); break;
            default: return;
        }
        e.Handled = true;
        InvalidateVisual();
        ColorChanged?.Invoke(CurrentColor);
    }

    private void Select(Point point)
    {
        var offset = point - new Point(Size / 2, Size / 2);
        hue = (Math.Atan2(offset.Y, offset.X) / Math.Tau + 1) % 1;
        saturation = Math.Min(1, offset.Length / Radius);
        InvalidateVisual();
        ColorChanged?.Invoke(CurrentColor);
    }

    public static Rgb FromHsv(double hue, double saturation, double value)
    {
        hue -= Math.Floor(hue);
        double chroma = value * saturation;
        double middle = chroma * (1 - Math.Abs(hue * 6 % 2 - 1));
        double offset = value - chroma;
        (double r, double g, double b) = ((int)(hue * 6)) switch
        {
            0 => (chroma, middle, 0d), 1 => (middle, chroma, 0d), 2 => (0d, chroma, middle),
            3 => (0d, middle, chroma), 4 => (middle, 0d, chroma), _ => (chroma, 0d, middle)
        };
        return new((byte)Math.Round((r + offset) * 255), (byte)Math.Round((g + offset) * 255),
            (byte)Math.Round((b + offset) * 255));
    }

    private static BitmapSource BuildGradient()
    {
        var pixels = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            double horizontal = x + 0.5 - Size / 2;
            double vertical = y + 0.5 - Size / 2;
            double distance = Math.Sqrt(horizontal * horizontal + vertical * vertical);
            if (distance >= Radius + 0.5) continue;
            var color = FromHsv(Math.Atan2(vertical, horizontal) / Math.Tau, Math.Min(1, distance / Radius), 1);
            int i = (y * Size + x) * 4;
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = (byte)Math.Clamp((Radius + 0.5 - distance) * 255, 0, 255);
        }
        var bitmap = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, pixels, Size * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
