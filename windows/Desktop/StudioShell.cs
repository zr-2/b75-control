using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed partial class MainWindow
{
    private readonly FluentNavigation navigationRail = new();
    private readonly TextBlock navigationTitle = Text("B75 Control", 15, Palette.Text, FontWeights.SemiBold);
    private readonly SegmentedRail layerRail = new(["Base layer", "Fn layer"], "Keymap layer", 28) { Width = 179 };
    private readonly ContentControl stageCanvas = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock stageHint = Text("", 11.5, Palette.Muted);
    private readonly TextBlock selectionSummary = Text("", 11.5, Palette.Muted);
    private readonly TextBlock statusMark = Text("•", 13, Palette.Muted);
    private readonly TextBlock draftIndicator = Text("", 11.5, Palette.Amber, FontWeights.SemiBold);
    private Button? rowButton;
    private Button? clearButton;
    private Border? profileBadge;
    private Action? keySelectionChanged;
    private Action? paintSelectionChanged;
    private uint stageModel;
    private bool patternEdited;
    private Settings? settingsDraft;

    private UIElement BuildNavigationPane()
    {
        navigationRail.SelectionRequested += index =>
        {
            var page = (Page)index;
            if (currentPage == page) return;
            StopRecording();
            currentPage = page;
            BuildPage(animate: true);
            scroller.ScrollToTop();
            if (page == Page.Macros && macro is null) _ = LoadMacro();
        };

        var pane = Stack(margin: new Thickness(8, 17, 8, 10));
        var brand = Stack(horizontal: true);
        brand.Margin = new Thickness(8, 0, 0, 9);
        var logo = new Border
        {
            Width = 31, Height = 31, CornerRadius = new CornerRadius(6),
            Child = Glyph("\uE765", 16, Palette.Accent)
        };
        Palette.Use(logo, Border.BackgroundProperty, Palette.SelectionSurface);
        brand.Children.Add(logo);
        navigationTitle.Margin = new Thickness(9, 0, 0, 0);
        navigationTitle.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(navigationTitle);
        Add(pane, brand);
        Add(pane, navigationRail);
        return pane;
    }

    private void SetNavigationCompact(bool compact)
    {
        navigationRail.SetCompact(compact);
        navigationTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private UIElement BuildHeader()
    {
        var bar = new DockPanel { LastChildFill = true, MinHeight = 48 };
        var actions = Stack(horizontal: true);
        actions.VerticalAlignment = VerticalAlignment.Center;
        connection.FontSize = 12;
        identifier.FontFamily = StudioControls.Monospace;
        identifier.FontSize = 10.5;
        var device = Stack(margin: new Thickness(0, 0, 13, 0));
        device.VerticalAlignment = VerticalAlignment.Center;
        Add(device, connection);
        Add(device, identifier, 2);
        actions.Children.Add(device);
        profileLabel.FontSize = 11.5;
        profileLabel.VerticalAlignment = VerticalAlignment.Center;
        profileBadge = Card(profileLabel, new Thickness(8, 4, 8, 4));
        profileBadge.VerticalAlignment = VerticalAlignment.Center;
        profileBadge.Margin = new Thickness(0, 0, 8, 0);
        profileBadge.Visibility = Visibility.Collapsed;
        actions.Children.Add(profileBadge);
        refresh.Content = Glyph("\uE72C", 14, Palette.Text);
        refresh.MinWidth = 34;
        refresh.Height = 32;
        refresh.Padding = new Thickness(8, 4, 8, 4);
        refresh.ToolTip = "Refresh keyboard settings";
        AutomationProperties.SetName(refresh, "Refresh");
        refresh.Click += async (_, _) => await Work("Reading the keyboard…", device => device.ReadState(), next =>
        {
            ApplyState(next);
            SetStatus("Keyboard settings refreshed.");
        });
        actions.Children.Add(refresh);
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);
        heading.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(heading);
        return bar;
    }

    private void UpdateProfileBadge()
    {
        if (profileBadge is not null)
            profileBadge.Visibility = state is not null && ActualWidth >= 810
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement BuildStage()
    {
        layerRail.SelectionRequested += index =>
        {
            bool function = index == 1;
            if (functionLayer == function) return;
            functionLayer = function;
            keyDraft = null;
            layerRail.Select(index);
            keySelectionChanged?.Invoke();
            RenderKeyboard();
            UpdateDraftIndicator();
        };

        var body = Stack();
        var bar = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(layerRail, Dock.Right);
        bar.Children.Add(layerRail);
        var stageTitle = Text("Keyboard layout", 16, Palette.Text, FontWeights.SemiBold);
        stageTitle.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(stageTitle);
        Add(body, bar);

        var top = Palette.Make(0xFF25272C).Color;
        var bottom = Palette.Make(0xFF191A1F).Color;
        var plate = new Border
        {
            Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), BorderBrush = Palette.Make(0x1AFFFFFF),
            Background = new LinearGradientBrush(top, bottom, 90), Child = stageCanvas
        };
        Add(body, plate, 11);

        var strip = new DockPanel { LastChildFill = true };
        var selection = Stack(horizontal: true);
        selectionSummary.FontFamily = StudioControls.Monospace;
        selectionSummary.VerticalAlignment = VerticalAlignment.Center;
        selection.Children.Add(selectionSummary);
        rowButton = StageAction("Select row", (_, _) => keyboardView?.SelectRow());
        clearButton = StageAction("Clear", (_, _) => keyboardView?.ClearSelection());
        selection.Children.Add(rowButton);
        selection.Children.Add(clearButton);
        DockPanel.SetDock(selection, Dock.Right);
        strip.Children.Add(selection);
        stageHint.VerticalAlignment = VerticalAlignment.Center;
        strip.Children.Add(stageHint);
        Add(body, strip, 11);
        return Card(body, new Thickness(15));
    }

    private Button StageAction(string title, RoutedEventHandler action)
    {
        var button = ActionButton(title, action);
        button.Margin = new Thickness(8, 0, 0, 0);
        button.MinHeight = button.Height = 26;
        button.Template = StudioControls.FlatButton;
        Palette.Use(button, Control.ForegroundProperty, Palette.Accent);
        button.FontSize = 11.5;
        return button;
    }

    private UIElement BuildFooter()
    {
        var bar = new DockPanel { LastChildFill = true };
        var details = Stack(horizontal: true);
        details.VerticalAlignment = VerticalAlignment.Center;
        Add(details, draftIndicator);
        DockPanel.SetDock(details, Dock.Right);
        bar.Children.Add(details);
        var activity = Stack(horizontal: true);
        statusMark.Width = 19;
        statusMark.VerticalAlignment = VerticalAlignment.Center;
        status.VerticalAlignment = VerticalAlignment.Center;
        Add(activity, statusMark);
        Add(activity, status);
        bar.Children.Add(activity);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var footer = new Border
        {
            Padding = new Thickness(24, 7, 24, 7), BorderThickness = new Thickness(0, 1, 0, 0), Child = bar
        };
        Palette.Use(footer, Border.BackgroundProperty, Palette.Surface);
        Palette.Use(footer, Border.BorderBrushProperty, Palette.Border);
        return footer;
    }

    private void EnsureKeyboard()
    {
        var model = state?.Identity.ModelId ?? (stageModel == 0 ? 1882u : stageModel);
        if (keyboardView is not null && stageModel == model) return;
        keyboardView?.StopFrames();
        stageModel = model;
        var next = new KeyboardView(KeyboardLayout.For(model));
        next.SelectionChanged += single =>
        {
            showKnob = false;
            if (single is byte slot && currentPage == Page.Lighting && lighting.Effect == Lighting.PerKey)
                PaintSelection([slot]);
            UpdateStage();
            keySelectionChanged?.Invoke();
            paintSelectionChanged?.Invoke();
            UpdateDraftIndicator();
        };
        next.KnobSelected += () =>
        {
            if (currentPage != Page.Keymap || next.Layout.Knob[0] is not byte slot) return;
            next.SelectOnly(slot);
            showKnob = true;
            keySelectionChanged?.Invoke();
        };
        keyboardView = next;
        stageCanvas.Content = next;
    }

    private void UpdateStage()
    {
        if (keyboardView is null) return;
        bool mapping = currentPage == Page.Keymap;
        bool painting = currentPage == Page.Lighting && lighting.Effect == Lighting.PerKey;
        bool selectable = mapping || painting;
        keyboardView.CanSelect = selectable;
        layerRail.Visibility = mapping ? Visibility.Visible : Visibility.Hidden;
        layerRail.Select(functionLayer ? 1 : 0, animate: false);
        int count = selectable ? keyboardView.Selected.Count : 0;
        selectionSummary.Text = count > 0 ? $"{count} selected" : "";
        rowButton!.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        clearButton!.Visibility = rowButton.Visibility;
        stageHint.Text = selectable
            ? "Drag to select a group   ·   Shift-click for a range   ·   Ctrl-click to add or remove"
            : "Keys respond while the configurator has focus";
        RenderKeyboard();
    }

    private void HandleKeyboard(KeyEventArgs e, bool down)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!e.IsRepeat && MapKey(key) is byte usage) keyboardView?.PhysicalKey(usage, down);
        CaptureMacroKey(e, down);
    }

    private void UpdateDraftIndicator()
    {
        if (state is null)
        {
            draftIndicator.Text = "";
            return;
        }
        bool lightingChanged = lighting != state.Lighting || patternEdited;
        bool settingsChanged = settingsDraft is not null && settingsDraft != state.Settings;
        bool mappingChanged = keyDraft is KeyAction action && keyboardView is not null &&
            keyboardView.Selected.Any(slot => (functionLayer ? state.Function : state.Base)[slot] != action);
        draftIndicator.Text = busy ? "Working…" :
            lightingChanged || settingsChanged || mappingChanged || MacroHasChanges() ? "Unsaved changes" : "";
    }
}
