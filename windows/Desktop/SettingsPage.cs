using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed partial class MainWindow
{
    private UIElement BuildSettings()
    {
        var page = Stack();
        var initial = settingsDraft ?? state?.Settings ?? new Settings(1, 120, 120, 1680, 1680, false, false, true, false);
        if (state is null)
            Add(page, Card(Text("Connect the keyboard in wired mode to change device settings.", 13, Palette.Muted)));
        var behavior = Section("Performance and behavior");
        var wireless = Section("Wireless sleep");
        var row = Columns(Card(behavior), Card(wireless));
        Add(page, row, state is null ? 13 : 0);

        var auto = Toggle("Automatically detect host OS", initial.AutoOs);
        var winLock = Toggle("Lock Windows key", initial.WinLock);
        var wasd = Toggle("Swap WASD and arrow keys", initial.SwapWasd);
        var mode = new ComboBox
        {
            ItemsSource = new[] { "Windows", "Mac" }, SelectedIndex = initial.MacMode ? 1 : 0, IsEnabled = !initial.AutoOs
        };
        var debounce = new Slider
        {
            Minimum = 1, Maximum = 10, TickFrequency = 1, IsSnapToTickEnabled = true,
            Value = initial.Debounce, AutoToolTipPlacement = AutoToolTipPlacement.TopLeft
        };
        Add(behavior, auto, 15);
        Add(behavior, Field("Keyboard mode", mode), 12);
        Add(behavior, winLock, 12);
        Add(behavior, wasd, 9);
        Add(behavior, Field("Debounce", debounce), 13);
        auto.Checked += (_, _) => mode.IsEnabled = false;
        auto.Unchecked += (_, _) => mode.IsEnabled = true;
        Add(behavior, Text("Switch actuation is fixed on this B75 Pro.", 11.5, Palette.Muted), 7);

        var sleepBt = Seconds("Bluetooth sleep", initial.SleepBt);
        var sleep24 = Seconds("2.4 GHz sleep", initial.Sleep24);
        var deepBt = Seconds("Bluetooth deep sleep", initial.DeepBt);
        var deep24 = Seconds("2.4 GHz deep sleep", initial.Deep24);
        Settings? Draft()
        {
            if (!ushort.TryParse(sleepBt.Text, out var bt) || !ushort.TryParse(sleep24.Text, out var wirelessSleep)
                || !ushort.TryParse(deepBt.Text, out var btDeep) || !ushort.TryParse(deep24.Text, out var wirelessDeep))
                return null;
            return new Settings((byte)debounce.Value, bt, wirelessSleep, btDeep, wirelessDeep,
                winLock.IsChecked == true, mode.SelectedIndex == 1, auto.IsChecked == true, wasd.IsChecked == true);
        }

        void Stage()
        {
            if (Draft() is { } edited) settingsDraft = edited;
            UpdateDraftIndicator();
        }
        foreach (var input in new[] { sleepBt, sleep24, deepBt, deep24 }) input.TextChanged += (_, _) => Stage();
        foreach (var input in new[] { auto, winLock, wasd })
        {
            input.Checked += (_, _) => Stage();
            input.Unchecked += (_, _) => Stage();
        }
        debounce.ValueChanged += (_, _) => Stage();
        mode.SelectionChanged += (_, _) => Stage();

        var apply = ActionButton("Save to device", async (_, _) =>
        {
            if (Draft() is not { } draft)
            {
                SetStatus("Enter sleep times between 0 and 65,535 seconds.", Palette.Amber);
                return;
            }
            await Work("Saving device settings…", device => device.SetSettings(draft), actual =>
            {
                if (state is not null) state = state with { Settings = actual };
                bool newerDraft = settingsDraft is not null && settingsDraft != draft;
                if (!newerDraft) settingsDraft = actual;
                if (!newerDraft && currentPage == Page.Settings) BuildPage();
                SetStatus("Settings saved to device.");
            });
        }, hardware: true, primary: true);
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        Add(page, apply, 13);

        var look = Section("Appearance");
        var options = new[] { (Backdrop.Mica, "Mica"), (Backdrop.Acrylic, "Acrylic glass"), (Backdrop.Solid, "Solid") };
        var backdrop = new ComboBox
        {
            ItemsSource = options.Select(option => option.Item2).ToArray(),
            SelectedIndex = Array.FindIndex(options, option => option.Item1 == backdropKind),
            MinWidth = 165
        };
        backdrop.SelectionChanged += (_, _) =>
        {
            if (backdrop.SelectedIndex < 0) return;
            backdropKind = options[backdrop.SelectedIndex].Item1;
            Glass.Apply(this, backdropKind);
        };
        var backdropField = Field("Window material", backdrop);
        backdropField.HorizontalAlignment = HorizontalAlignment.Left;
        Add(look, backdropField, 11);
        Add(look, Text("The app follows your Windows light or dark theme.", 12, Palette.Muted), 8);
        Add(page, Card(look), 15);
        return page;

        TextBox Seconds(string label, ushort value)
        {
            var input = new TextBox { Text = value.ToString(), MaxLength = 5, MinWidth = 68, FontFamily = StudioControls.Monospace };
            Add(wireless, Field(label + " (seconds)", input), 10);
            return input;
        }
    }

    private static CheckBox Toggle(string name, bool value) => new() { Content = name, IsChecked = value };
}
