using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Yunzii.Desktop;

internal enum Backdrop
{
    Solid = 1,
    Mica = 2,
    Acrylic = 3
}

internal static class Glass
{
    public static void Apply(Window window, Backdrop backdrop)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        var frame = HwndSource.FromHwnd(handle);
        bool dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is int mode && mode == 0;
        var solid = SystemParameters.HighContrast ? SystemColors.WindowBrush :
            window.TryFindResource("ApplicationBackgroundBrush") as SolidColorBrush ??
            Palette.Make(dark ? 0xFF202020 : 0xFFF3F3F3);
        window.Background = solid;
        if (frame?.CompositionTarget is not { } target) return;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            Set(handle, 20, dark && !SystemParameters.HighContrast ? 1 : 0); // DWMWA_USE_IMMERSIVE_DARK_MODE
            Set(handle, 33, 2); // DWMWA_WINDOW_CORNER_PREFERENCE / ROUND
        }

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            bool material = !SystemParameters.HighContrast && backdrop != Backdrop.Solid;
            var margin = new Margins();
            if (material) margin.Left = margin.Right = margin.Top = margin.Bottom = -1;
            if (Set(handle, 38, material ? (int)backdrop : (int)Backdrop.Solid) == 0 &&
                DwmExtendFrameIntoClientArea(handle, ref margin) == 0 && material)
            {
                target.BackgroundColor = Colors.Transparent;
                window.Background = Brushes.Transparent;
                return;
            }
        }

        target.BackgroundColor = solid.Color;
    }

    private static int Set(IntPtr window, int attribute, int value) =>
        DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);
}

internal static class Palette
{
    public static readonly SolidColorBrush Solid = Make(0xFF0D0E11);
    public static readonly SolidColorBrush Surface = Make(0xFF14161B);
    public static readonly SolidColorBrush SurfaceDark = Make(0xFF101115);
    public static readonly SolidColorBrush Border = Make(0x14FFFFFF);
    public static readonly SolidColorBrush SelectionSurface = Make(0xFF252A34);
    public static readonly SolidColorBrush SelectionBorder = Make(0x455C6B85);
    public static readonly SolidColorBrush Text = Make(0xFFECEEF2);
    public static readonly SolidColorBrush Muted = Make(0xFFA0A6B2);
    public static readonly SolidColorBrush Accent = Make(0xFFD4DDEB);
    public static readonly SolidColorBrush Green = Make(0xFF9BD8BC);
    public static readonly SolidColorBrush Amber = Make(0xFFEAC892);
    public static readonly SolidColorBrush Error = Make(0xFFFFB3AE);
    public static readonly SolidColorBrush KeyLegend = Make(0xFFF2F4F7);

    private static readonly Dictionary<Brush, string> ResourceKeys = new()
    {
        [Solid] = "ApplicationBackgroundBrush",
        [Surface] = "CardBackgroundFillColorDefaultBrush",
        [SurfaceDark] = "ControlAltFillColorSecondaryBrush",
        [Border] = "DividerStrokeColorDefaultBrush",
        [SelectionSurface] = "ControlFillColorDefaultBrush",
        [SelectionBorder] = "ControlStrokeColorDefaultBrush",
        [Text] = "TextFillColorPrimaryBrush",
        [Muted] = "TextFillColorSecondaryBrush",
        [Accent] = "AccentTextFillColorPrimaryBrush",
        [Green] = "SystemFillColorSuccessBrush",
        [Amber] = "SystemFillColorCautionBrush",
        [Error] = "SystemFillColorCriticalBrush"
    };

    public static void Use(FrameworkElement element, DependencyProperty property, Brush brush)
    {
        element.SetValue(property, brush);
        if (ResourceKeys.TryGetValue(brush, out var key)) element.SetResourceReference(property, key);
    }

    public static SolidColorBrush Make(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
