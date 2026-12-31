using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed partial class MainWindow
{
    private byte macroSlot;
    private KeyboardMacro? macro;
    private byte[]? savedMacro;
    private bool recording;
    private readonly HashSet<byte> held = [];
    private long lastKeyTime;
    private Action? refreshMacroEditor;

    private UIElement BuildMacros()
    {
        refreshMacroEditor = null;
        var page = Stack();
        var panel = Section("Onboard macro");
        Add(page, Card(panel));
        var slot = new ComboBox
        {
            ItemsSource = Enumerable.Range(1, GearHub.MacroCount).Select(number => $"Slot {number}").ToArray(),
            SelectedIndex = macroSlot, MinWidth = 110
        };
        var header = Stack(horizontal: true);
        header.Children.Add(Field("Macro slot", slot));
        var read = ActionButton("Read slot", async (_, _) => await LoadMacro(), hardware: true);
        read.VerticalAlignment = VerticalAlignment.Bottom;
        read.Margin = new Thickness(9, 0, 0, 0);
        header.Children.Add(read);
        Add(panel, header, 11);
        hardwareControls.Add(slot);
        slot.SelectionChanged += (_, _) =>
        {
            if (slot.SelectedIndex < 0 || slot.SelectedIndex == macroSlot) return;
            StopRecording();
            macroSlot = (byte)slot.SelectedIndex;
            macro = null;
            BuildPage();
            _ = LoadMacro();
        };
        if (macro is not { } draft)
        {
            Add(panel, Text("Read an onboard slot to edit its keystrokes and delays.", 13, Palette.Muted), 12);
            return page;
        }

        var actions = new WrapPanel();
        var record = ActionButton("Record keystrokes", (_, _) =>
        {
            if (recording) StopRecording();
            else
            {
                recording = true;
                held.Clear();
                lastKeyTime = Stopwatch.GetTimestamp();
                SetStatus("Recording in this window. Press Esc to stop.", Palette.Green);
                refreshMacroEditor?.Invoke();
            }
        });
        var repeats = new TextBox { Text = draft.Repeats.ToString(), Width = 78, MaxLength = 5, FontFamily = StudioControls.Monospace };
        repeats.TextChanged += (_, _) =>
        {
            if (ushort.TryParse(repeats.Text, out var count) && count > 0) draft.Repeats = count;
            UpdateDraftIndicator();
        };
        var addKey = new ComboBox
        {
            ItemsSource = KeyCatalog.MacroKeys().ToArray(), DisplayMemberPath = nameof(ActionChoice.Name),
            SelectedIndex = 0, Width = 116
        };
        var append = ActionButton("Add key tap", (_, _) =>
        {
            if (addKey.SelectedItem is not ActionChoice choice) return;
            draft.Steps.Add(new(choice.Action.Usage, true, 30));
            draft.Steps.Add(new(choice.Action.Usage, false, 30));
            refreshMacroEditor?.Invoke();
        });
        var clear = ActionButton("Clear draft", (_, _) => { draft.Steps.Clear(); refreshMacroEditor?.Invoke(); });
        var save = ActionButton("Save macro", async (_, _) =>
        {
            if (recording) StopRecording();
            if (!ushort.TryParse(repeats.Text, out var count) || count == 0)
            {
                SetStatus("Repeats must be between 1 and 65,535.", Palette.Amber);
                return;
            }
            byte[] bytes;
            try { bytes = draft.Encode(); }
            catch (System.IO.InvalidDataException error) { SetStatus(error.Message, Palette.Error); return; }
            var active = macroSlot;
            await Work("Saving macro…", device => { device.SetMacro(active, bytes); return true; },
                _ =>
                {
                    if (macroSlot == active) savedMacro = bytes;
                    SetStatus($"Macro slot {active + 1} saved to device.");
                });
        }, hardware: true, primary: true);
        foreach (var button in new[] { record, append, clear, save })
            button.Margin = new Thickness(0, 3, 8, 0);
        actions.Children.Add(record);
        actions.Children.Add(clear);
        actions.Children.Add(save);
        Add(panel, actions, 15);
        var options = Stack(horizontal: true, margin: new Thickness(0, 8, 0, 0));
        var repeatField = Field("Repeats", repeats);
        repeatField.Margin = new Thickness(0, 0, 10, 0);
        options.Children.Add(repeatField);
        options.Children.Add(Field("Keystroke", addKey));
        append.VerticalAlignment = VerticalAlignment.Bottom;
        append.Margin = new Thickness(8, 0, 0, 0);
        options.Children.Add(append);
        Add(panel, options);
        var list = Stack();
        var scroll = new ScrollViewer { Content = list, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Add(panel, scroll, 16);
        Refresh();
        refreshMacroEditor = Refresh;
        return page;

        void Refresh()
        {
            UpdateDraftIndicator();
            record.Content = recording ? "Stop recording" : "Record keystrokes";
            append.IsEnabled = clear.IsEnabled = !recording;
            list.Children.Clear();
            if (draft.Steps.Count == 0)
            {
                Add(list, Text("This slot is empty.", 13, Palette.Muted));
                return;
            }
            for (int index = 0; index < draft.Steps.Count; index++)
            {
                int rowIndex = index;
                var step = draft.Steps[index];
                var row = new Grid { Margin = new Thickness(0, 0, 6, 5) };
                foreach (var width in new[] { 30, 130, 75, 87, 83 })
                    row.ColumnDefinitions.Add(new() { Width = new GridLength(width) });
                Place(Text($"{index + 1}", 12, Palette.Muted), 0);
                Place(Text(step.IsMouseMove ? $"Mouse ({step.X}, {step.Y})" : KeyCatalog.UsageLabel(step.Usage), 13, Palette.Text), 1);
                Place(Text(step.IsMouseMove ? "Move" : step.Down ? "Press" : "Release", 12, Palette.Muted), 2);
                var delay = new TextBox { Text = step.Delay.ToString(), MaxLength = 5, IsEnabled = !recording,
                    FontFamily = StudioControls.Monospace, ToolTip = "Delay in milliseconds" };
                delay.Margin = new Thickness(0, 0, 9, 0);
                delay.LostKeyboardFocus += (_, _) =>
                {
                    if (rowIndex >= draft.Steps.Count || !ReferenceEquals(draft.Steps[rowIndex], step)) return;
                    if (ushort.TryParse(delay.Text, out var ms) && (!step.IsMouseMove || ms <= byte.MaxValue))
                        draft.Steps[rowIndex] = step with { Delay = ms };
                    else
                        delay.Text = draft.Steps[rowIndex].Delay.ToString();
                    UpdateDraftIndicator();
                };
                Place(delay, 3);
                var remove = ActionButton("Remove", (_, _) => { draft.Steps.RemoveAt(rowIndex); Refresh(); });
                remove.IsEnabled = !recording;
                Place(remove, 4);
                Add(list, row);

                void Place(FrameworkElement element, int column)
                {
                    Grid.SetColumn(element, column);
                    element.VerticalAlignment = VerticalAlignment.Center;
                    row.Children.Add(element);
                }
            }
        }
    }

    private async Task LoadMacro()
    {
        if (recording) return;
        var slot = macroSlot;
        await Work("Reading macro slot…", device => KeyboardMacro.Decode(device.ReadMacro(slot)), data =>
        {
            if (slot == macroSlot)
            {
                macro = data;
                savedMacro = data.Encode();
            }
            if (currentPage == Page.Macros) BuildPage();
            SetStatus($"Macro slot {slot + 1} loaded.");
        });
    }

    private bool MacroHasChanges()
    {
        if (macro is null || savedMacro is null) return false;
        try { return !macro.Encode().SequenceEqual(savedMacro); }
        catch (System.IO.InvalidDataException) { return true; }
    }

    private void CaptureMacroKey(KeyEventArgs e, bool down)
    {
        if (!recording || macro is null) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && down) { StopRecording(); return; }
        if (e.IsRepeat || MapKey(key) is not byte usage) return;
        if (down ? !held.Add(usage) : !held.Remove(usage)) return;
        AppendStep(usage, down);
        if (macro.Steps.Count + held.Count >= 60) StopRecording();
        else refreshMacroEditor?.Invoke();
    }

    private void AppendStep(byte usage, bool down)
    {
        var elapsed = Stopwatch.GetElapsedTime(lastKeyTime);
        lastKeyTime = Stopwatch.GetTimestamp();
        macro?.Steps.Add(new(usage, down, (ushort)Math.Min(ushort.MaxValue, elapsed.TotalMilliseconds)));
    }

    private void StopRecording()
    {
        if (!recording) return;
        recording = false;
        foreach (var usage in held) AppendStep(usage, false);
        held.Clear();
        refreshMacroEditor?.Invoke();
        SetStatus("Recording stopped. Save the macro to program it on the keyboard.");
    }

    private static byte? MapKey(Key key)
    {
        int code = KeyInterop.VirtualKeyFromKey(key);
        return code switch
        {
            >= 0x41 and <= 0x5A => (byte)(code - 0x41 + 4),
            >= 0x31 and <= 0x39 => (byte)(code - 0x31 + 30),
            0x30 => 39,
            >= 0x70 and <= 0x7B => (byte)(code - 0x70 + 58),
            >= 0x7C and <= 0x87 => (byte)(code - 0x7C + 104),
            0x0D => 40, 0x08 => 42, 0x09 => 43, 0x20 => 44, 0xBD => 45, 0xBB => 46, 0xDB => 47, 0xDD => 48,
            0xDC => 49, 0xBA => 51, 0xDE => 52, 0xC0 => 53, 0xBC => 54, 0xBE => 55, 0xBF => 56, 0x14 => 57,
            0x2C => 70, 0x91 => 71, 0x13 => 72, 0x2D => 73, 0x24 => 74, 0x21 => 75, 0x2E => 76, 0x23 => 77,
            0x22 => 78, 0x27 => 79, 0x25 => 80, 0x28 => 81, 0x26 => 82,
            0xA2 => 224, 0xA0 => 225, 0xA4 => 226, 0x5B => 227, 0xA3 => 228, 0xA1 => 229, 0xA5 => 230, 0x5C => 231,
            _ => null
        };
    }
}
