using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed partial class MainWindow
{
    private bool functionLayer;
    private bool showKnob;
    private int actionCategory;
    private KeyAction? keyDraft;

    private UIElement BuildKeymap()
    {
        var keyboard = keyboardView!;
        var layout = keyboard.Layout;
        var target = Section("Selection");
        var picker = Section("Assign an action");
        var assignment = Text("", 21, Palette.Text, FontWeights.SemiBold);
        var current = Text("", 12, Palette.Muted);
        var pending = Text("", 12, Palette.Accent);
        Add(target, assignment, 14);
        Add(target, current, 6);
        Add(target, pending, 9);

        var knobActions = new WrapPanel();
        string[] knobNames = ["Counterclockwise", "Press", "Clockwise"];
        for (int i = 0; i < knobNames.Length; i++)
        {
            byte? slot = layout.Knob[i];
            var button = ActionButton(knobNames[i], (_, _) =>
            {
                if (slot is not byte key) return;
                keyboard.SelectOnly(key);
                showKnob = true;
                RefreshSelection();
            });
            button.Margin = new Thickness(0, 0, 6, 3);
            button.IsEnabled = slot.HasValue;
            if (!slot.HasValue) button.ToolTip = "The firmware manages this knob action.";
            knobActions.Children.Add(button);
        }
        Add(target, knobActions, 13);

        var filters = new WrapPanel();
        var category = new ComboBox { ItemsSource = KeyCatalog.Categories, SelectedIndex = actionCategory, Width = 125 };
        var search = new TextBox { Width = 160, ToolTip = "Filter actions" };
        filters.Children.Add(Field("Category", category));
        var searchField = Field("Filter actions", search);
        searchField.Margin = new Thickness(9, 0, 0, 0);
        filters.Children.Add(searchField);
        Add(picker, filters, 10);
        var actions = new ListBox
        {
            Height = 113, DisplayMemberPath = nameof(ActionChoice.Name)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(actions, ScrollBarVisibility.Disabled);
        Add(picker, actions, 8);
        var assign = ActionButton("Save to device", async (_, _) => await Assign(), hardware: true, primary: true);
        assign.HorizontalAlignment = HorizontalAlignment.Left;
        Add(picker, assign, 9);

        bool refreshing = false;
        void RefreshChoices()
        {
            refreshing = true;
            actionCategory = Math.Max(0, category.SelectedIndex);
            var matching = KeyCatalog.Get(actionCategory)
                .Where(choice => choice.Name.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            actions.ItemsSource = matching;
            actions.SelectedItem = matching.FirstOrDefault(choice => choice.Action == keyDraft);
            refreshing = false;
        }

        void RefreshSelection()
        {
            knobActions.Visibility = showKnob ? Visibility.Visible : Visibility.Collapsed;
            int count = keyboard.Selected.Count;
            current.Text = "";
            if (count == 0)
            {
                assignment.Text = "Select keys";
                current.Text = "Click a key or drag across a group on the canvas.";
            }
            else if (count == 1)
            {
                var slot = keyboard.Selected.First();
                assignment.Text = layout.Keys.FirstOrDefault(key => key.Slot == slot)?.Label
                    ?? (layout.Knob[0] == slot ? "Knob left" : "Knob right");
                if (state is not null)
                {
                    var bound = (functionLayer ? state.Function : state.Base)[slot];
                    current.Text = $"Current  {KeyCatalog.Label(bound, transparent: functionLayer)}";
                }
            }
            else
            {
                assignment.Text = $"{count} keys";
                if (state is not null)
                {
                    var layer = functionLayer ? state.Function : state.Base;
                    var bindings = keyboard.Selected.Select(slot => layer[slot]).Distinct().Take(2).ToArray();
                    current.Text = bindings.Length == 1
                        ? $"Current  {KeyCatalog.Label(bindings[0], transparent: functionLayer)}"
                        : "Mixed assignments";
                }
            }

            pending.Text = keyDraft is KeyAction action && count > 0
                ? $"Draft  {KeyCatalog.Label(action, transparent: functionLayer)}" : "";
            RenderKeyboard();
            UpdateDraftIndicator();
        }

        async Task Assign()
        {
            if (keyboard.Selected.Count == 0 || state is not { } active || keyDraft is not KeyAction draft)
            {
                SetStatus("Select one or more keys and choose an action.", Palette.Amber);
                return;
            }
            var slots = keyboard.Selected.ToArray();
            bool layer = functionLayer;
            await Work("Saving key assignments…", board => board.SetKeys(active.Profile, layer, slots, draft), updated =>
            {
                if (state is not null) state = layer ? state with { Function = updated } : state with { Base = updated };
                if (layer == functionLayer && keyDraft == draft && slots.ToHashSet().SetEquals(keyboard.Selected))
                    keyDraft = null;
                if (currentPage == Page.Keymap)
                {
                    RefreshChoices();
                    RefreshSelection();
                }
                SetStatus(slots.Length == 1 ? "Key assignment saved to device." : $"{slots.Length} assignments saved to device.");
            });
        }

        category.SelectionChanged += (_, _) => RefreshChoices();
        search.TextChanged += (_, _) => RefreshChoices();
        actions.SelectionChanged += (_, _) =>
        {
            if (refreshing || actions.SelectedItem is not ActionChoice choice) return;
            keyDraft = choice.Action;
            RefreshSelection();
        };
        actions.MouseDoubleClick += async (_, _) => await Assign();
        actions.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await Assign(); }
        };
        keySelectionChanged = RefreshSelection;
        RefreshChoices();
        RefreshSelection();
        return Columns(Card(target), Card(picker));
    }

}

internal sealed record ActionChoice(string Name, KeyAction Action);

internal static class KeyCatalog
{
    public static readonly string[] Categories = ["Basic", "Navigation", "Media", "Lighting", "Layers", "Mouse", "Macros"];
    private static readonly Dictionary<byte, string> Names = new()
    {
        [40] = "Enter", [41] = "Esc", [42] = "Backspace", [43] = "Tab", [44] = "Space", [45] = "-",
        [46] = "=", [47] = "[", [48] = "]", [49] = "\\", [50] = "ISO #", [51] = ";", [52] = "'", [53] = "`",
        [54] = ",", [55] = ".", [56] = "/", [57] = "Caps", [70] = "Print Screen", [71] = "Scroll Lock",
        [72] = "Pause", [73] = "Insert", [74] = "Home", [75] = "Page Up", [76] = "Delete", [77] = "End",
        [78] = "Page Down", [79] = "→", [80] = "←", [81] = "↓", [82] = "↑", [83] = "Num Lock",
        [84] = "Num /", [85] = "Num *", [86] = "Num -", [87] = "Num +", [88] = "Num Enter", [98] = "Num 0",
        [99] = "Num .", [100] = "ISO \\", [101] = "Menu", [224] = "Left Ctrl", [225] = "Left Shift",
        [226] = "Left Alt", [227] = "Left Win", [228] = "Right Ctrl", [229] = "Right Shift",
        [230] = "Right Alt", [231] = "Right Win"
    };

    private static readonly ActionChoice[] Media =
    [
        Choice("Mute", 3, 0, 0xE2), Choice("Volume +", 3, 0, 0xE9), Choice("Volume −", 3, 0, 0xEA),
        Choice("Play / Pause", 3, 0, 0xCD), Choice("Next track", 3, 0, 0xB5), Choice("Previous track", 3, 0, 0xB6),
        Choice("Stop", 3, 0, 0xB7), Choice("Screen brighter", 3, 0, 0x6F), Choice("Screen dimmer", 3, 0, 0x70),
        Choice("Calculator", 3, 0, 0x92, 1)
    ];
    private static readonly ActionChoice[] Light =
    [
        Choice("Backlight on / off", 13, 0, 0), Choice("Next effect", 13, 1, 0), Choice("Next color", 13, 5, 1),
        Choice("Brighter", 13, 2, 1), Choice("Dimmer", 13, 2, 2),
        Choice("Faster", 13, 3, 1), Choice("Slower", 13, 3, 2)
    ];
    private static readonly ActionChoice[] Special =
    [
        Choice("Fn", 10, 1, 0), Choice("Power Save", 10, 12, 0), Choice("Wheel mode", 10, 14, 0),
        Choice("Caps Indicator", 10, 17, 0)
    ];
    private static readonly ActionChoice[] Mouse =
    [
        Choice("Left click", 1, 0, 240), Choice("Right click", 1, 0, 241), Choice("Middle click", 1, 0, 242),
        Choice("Back button", 1, 0, 243), Choice("Forward button", 1, 0, 244), Choice("Move left", 1, 0, 246, 251),
        Choice("Move right", 1, 0, 246, 5), Choice("Move up", 1, 0, 247, 251), Choice("Move down", 1, 0, 247, 5),
        Choice("Wheel up", 1, 0, 245, 1), Choice("Wheel down", 1, 0, 245, 255)
    ];

    public static IEnumerable<ActionChoice> Get(int category) => category switch
    {
        1 => Standard(70, 32), 2 => Media, 3 => Light, 4 => Special, 5 => Mouse,
        6 => Enumerable.Range(0, GearHub.MacroCount).Select(slot => Choice($"Macro {slot + 1}", 9, 0, (byte)slot)),
        _ => new[] { Choice("Unassigned / Transparent", 0, 0, 0) }
            .Concat(Standard(4, 66)).Concat(Standard(104, 12)).Concat(Standard(224, 8))
    };

    public static IEnumerable<ActionChoice> MacroKeys() =>
        Standard(4, 98).Concat(Standard(104, 12)).Concat(Standard(224, 8));

    private static IEnumerable<ActionChoice> Standard(int start, int count) =>
        Enumerable.Range(start, count).Select(code => Choice(UsageLabel((byte)code), 0, 0, (byte)code));

    private static ActionChoice Choice(string label, byte a, byte b, byte c, byte d = 0) => new(label, new(a, b, c, d));

    public static string UsageLabel(byte usage) => usage switch
    {
        >= 4 and <= 29 => ((char)('A' + usage - 4)).ToString(),
        >= 30 and <= 38 => (usage - 29).ToString(),
        39 => "0",
        >= 58 and <= 69 => $"F{usage - 57}",
        >= 104 and <= 115 => $"F{usage - 91}",
        >= 89 and <= 97 => $"Num {usage - 88}",
        >= 240 and <= 244 => Mouse[usage - 240].Name,
        _ => Names.GetValueOrDefault(usage) ?? $"HID {usage:X2}"
    };

    public static string Label(KeyAction action, bool compact = false, bool transparent = false)
    {
        if (action == default) return compact ? "—" : transparent ? "Inherits Base" : "Unassigned";
        string label = action switch
        {
            { Type: 0, Parameter: 0, Extra: 0 } => UsageLabel(action.Usage),
            { Type: 9 } => $"Macro {action.Usage + 1}",
            _ => Media.Concat(Light).Concat(Special).Concat(Mouse)
                .FirstOrDefault(choice => choice.Action == action)?.Name ?? Convert.ToHexString(action.Bytes)
        };

        if (!compact) return label;
        return label switch
        {
            "Left Ctrl" => "Ctrl", "Right Ctrl" => "Ctrl", "Left Shift" => "Shift", "Right Shift" => "Shift",
            "Left Win" => "Win", "Right Win" => "Win", "Left Alt" => "Alt", "Right Alt" => "Alt",
            "Page Up" => "PgUp", "Page Down" => "PgDn", "Delete" => "Del", "Insert" => "Ins",
            _ => label.Length > 9 ? label[..8] + "…" : label
        };
    }
}
