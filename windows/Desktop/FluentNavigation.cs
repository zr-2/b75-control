using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Yunzii.Desktop;

internal sealed class FluentNavigation : Grid
{
    private const double ItemHeight = 42;
    private readonly ListBox list = new()
    {
        Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    private readonly Border marker;
    private readonly TranslateTransform position = new();
    private readonly List<TextBlock> labels = [];
    private bool synchronizing;
    private int lastSelected = -1;

    public FluentNavigation()
    {
        AutomationProperties.SetName(list, "Configurator modes");
        KeyboardNavigation.SetDirectionalNavigation(list, KeyboardNavigationMode.Contained);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemContainerStyle = NavigationItemStyle;
        Children.Add(list);

        (string Name, string Glyph)[] items =
        [
            ("Lighting", "\uE706"), ("Keymap", "\uE765"), ("Macros", "\uE7C8"),
            ("Settings", "\uE713"), ("Profiles", "\uE8B7")
        ];
        foreach (var (name, glyph) in items)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var icon = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16,
                Width = 20, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            line.Children.Add(icon);
            var label = new TextBlock
            {
                Text = name, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 13
            };
            labels.Add(label);
            line.Children.Add(label);
            var item = new ListBoxItem { Content = line, ToolTip = name, Style = NavigationItemStyle };
            AutomationProperties.SetName(item, name);
            list.Items.Add(item);
        }

        var overlay = new Canvas { IsHitTestVisible = false };
        marker = new Border
        {
            Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5),
            RenderTransform = position, Visibility = Visibility.Collapsed
        };
        marker.SetResourceReference(Border.BackgroundProperty, "NavigationViewSelectionIndicatorForeground");
        Canvas.SetLeft(marker, 1);
        overlay.Children.Add(marker);
        Children.Add(overlay);

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            SetMarker(list.SelectedIndex, animate: lastSelected >= 0);
            if (!synchronizing) SelectionRequested?.Invoke(list.SelectedIndex);
        };
    }

    public event Action<int>? SelectionRequested;

    public void Select(int index)
    {
        if (list.SelectedIndex == index) return;
        synchronizing = true;
        list.SelectedIndex = index;
        synchronizing = false;
    }

    public void SetCompact(bool compact)
    {
        foreach (var label in labels)
            label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetMarker(int selected, bool animate)
    {
        var before = position.Y;
        var target = selected * ItemHeight + (ItemHeight - marker.Height) / 2;
        position.BeginAnimation(TranslateTransform.YProperty, null);
        position.Y = target;
        marker.Visibility = Visibility.Visible;
        if (animate && StudioMotion.Enabled)
        {
            var slide = StudioMotion.Ease(before, target, 180);
            slide.FillBehavior = FillBehavior.Stop;
            position.BeginAnimation(TranslateTransform.YProperty, slide);
        }
        lastSelected = selected;
    }

    private static readonly Style NavigationItemStyle = (Style)XamlReader.Parse("""
        <Style TargetType="ListBoxItem" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Setter Property="Height" Value="42"/>
          <Setter Property="Padding" Value="12,0,8,0"/>
          <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
          <Setter Property="VerticalContentAlignment" Value="Center"/>
          <Setter Property="Foreground" Value="{DynamicResource TextFillColorPrimaryBrush}"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ListBoxItem">
                <Border x:Name="Surface" Background="Transparent" Margin="0,2" CornerRadius="5"
                        Padding="{TemplateBinding Padding}">
                  <ContentPresenter VerticalAlignment="Center" HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Surface" Property="Background"
                            Value="{DynamicResource NavigationViewItemBackgroundPointerOver}"/>
                  </Trigger>
                  <Trigger Property="IsSelected" Value="True">
                    <Setter TargetName="Surface" Property="Background"
                            Value="{DynamicResource NavigationViewItemBackgroundSelectedLeftFluent}"/>
                  </Trigger>
                  <Trigger Property="IsKeyboardFocused" Value="True">
                    <Setter TargetName="Surface" Property="BorderBrush"
                            Value="{DynamicResource KeyboardFocusBorderColorBrush}"/>
                    <Setter TargetName="Surface" Property="BorderThickness" Value="1"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);
}
