using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Yunzii.Desktop;

internal static class StudioMotion
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    public static void Reveal(FrameworkElement element)
    {
        if (!Enabled) return;
        var offset = new TranslateTransform(0, 9);
        element.RenderTransform = offset;
        offset.BeginAnimation(TranslateTransform.YProperty, Ease(9, 0, 185));
        element.BeginAnimation(UIElement.OpacityProperty, Ease(0.20, 1, 165));
    }

    public static DoubleAnimation Ease(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
}

internal sealed class SegmentedRail : Border
{
    private readonly Grid rail = new();
    private readonly Border pill;
    private readonly TranslateTransform position = new();
    private readonly Button[] choices;
    private int selected = -1;

    public SegmentedRail(IReadOnlyList<string> labels, string name, double height = 34)
    {
        AutomationProperties.SetName(this, name);
        Palette.Use(this, BackgroundProperty, Palette.SurfaceDark);
        Palette.Use(this, BorderBrushProperty, Palette.Border);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(9);
        Padding = new Thickness(2);
        Child = rail;
        var overlay = new Canvas { IsHitTestVisible = false };
        pill = new Border
        {
            Height = height,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            RenderTransform = position
        };
        Palette.Use(pill, BackgroundProperty, Palette.SelectionSurface);
        Palette.Use(pill, BorderBrushProperty, Palette.SelectionBorder);
        overlay.Children.Add(pill);
        Grid.SetColumnSpan(overlay, labels.Count);
        rail.Children.Add(overlay);

        choices = new Button[labels.Count];
        for (int i = 0; i < labels.Count; i++)
        {
            rail.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            int index = i;
            var button = new Button
            {
                Content = labels[i], FontSize = 12, FontWeight = FontWeights.SemiBold, Height = height,
                Padding = new Thickness(9, 0, 9, 0), Foreground = Palette.Muted,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Template = StudioControls.FlatButton
            };
            AutomationProperties.SetName(button, labels[i]);
            button.Click += (_, _) => SelectionRequested?.Invoke(index);
            Grid.SetColumn(button, i);
            choices[i] = button;
            rail.Children.Add(button);
        }
        rail.SizeChanged += (_, _) => MovePill(false);
    }

    public event Action<int>? SelectionRequested;

    public void Select(int index, bool animate = true)
    {
        if (selected == index) return;
        selected = index;
        for (int i = 0; i < choices.Length; i++)
        {
            Palette.Use(choices[i], Control.ForegroundProperty, i == index ? Palette.Text : Palette.Muted);
            AutomationProperties.SetHelpText(choices[i], i == index ? "Selected" : "");
        }
        MovePill(animate);
    }

    private void MovePill(bool animate)
    {
        double width = rail.ActualWidth / choices.Length;
        pill.Width = width;
        pill.Visibility = selected < 0 ? Visibility.Hidden : Visibility.Visible;
        double target = Math.Max(0, selected) * width;
        double origin = position.X;
        position.BeginAnimation(TranslateTransform.XProperty, null);
        position.X = target;
        if (animate && StudioMotion.Enabled && Math.Abs(origin - target) > 0.1)
        {
            var movement = StudioMotion.Ease(origin, target, 185);
            movement.FillBehavior = FillBehavior.Stop;
            position.BeginAnimation(TranslateTransform.XProperty, movement);
        }
    }
}

internal static class StudioControls
{
    public static readonly FontFamily Monospace = new("Cascadia Mono, Consolas");
    public static ControlTemplate FlatButton { get; } = Parse<ControlTemplate>("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <Border x:Name="Hit" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" CornerRadius="6"
                  Background="Transparent" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True" />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Hit" Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}"/>
            </Trigger>
            <Trigger Property="IsPressed" Value="True">
              <Setter TargetName="Hit" Property="Background" Value="{DynamicResource SubtleFillColorTertiaryBrush}"/>
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="Hit" Property="BorderBrush" Value="{DynamicResource KeyboardFocusBorderColorBrush}"/>
              <Setter TargetName="Hit" Property="BorderThickness" Value="1"/>
            </Trigger>
            <Trigger Property="IsEnabled" Value="False">
              <Setter Property="Opacity" Value="0.45"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    public static void StyleSlider(Slider slider)
    {
        slider.AutoToolTipPlacement = AutoToolTipPlacement.TopLeft;
        slider.IsMoveToPointEnabled = true;
    }

    private static T Parse<T>(string source) => (T)XamlReader.Parse(source);
}
