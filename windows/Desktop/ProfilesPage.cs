using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed partial class MainWindow
{
    private string profileName = "My B75 setup";
    private KeyboardProfile? openProfile;
    private SegmentedRail? profileRail;

    private UIElement BuildProfiles()
    {
        var page = Stack();
        var onboard = Section("Onboard profiles");
        var presets = new SegmentedRail(["Profile 1", "Profile 2", "Profile 3"], "Onboard profiles")
        {
            Width = 330,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = board is not null && !busy
        };
        profileRail = presets;
        presets.Select(state is null ? -1 : state.Profile, animate: false);
        presets.SelectionRequested += async index =>
        {
            byte selected = (byte)index;
            if (state?.Profile == selected) return;
            await Work("Switching onboard profile…", device => device.SetProfile(selected), next =>
            {
                ApplyState(next, rebuild: currentPage != Page.Profiles);
                profileRail?.Select(next.Profile);
                SetStatus($"Onboard profile {next.Profile + 1} selected.");
            });
        };
        Add(onboard, presets, 13);
        Add(page, Card(onboard));
        var local = Section("Local profiles");
        var name = new TextBox { Text = profileName, Width = 180, MaxLength = 64 };
        name.TextChanged += (_, _) => profileName = name.Text;
        var actions = new WrapPanel();
        var backup = ActionButton("Back up active profile", async (_, _) =>
        {
            var title = profileName.Trim();
            if (title.Length == 0) { SetStatus("Enter a profile name.", Palette.Amber); return; }
            var colors = activePattern is null ? null : (Rgb[])activePattern.Clone();
            await Work("Reading keyboard settings and the macro bank…", device => device.Backup(title, colors), copy =>
            {
                openProfile = copy;
                ProfileFiles.SaveLocal(copy);
                if (currentPage == Page.Profiles) BuildPage();
                SetStatus("Profile saved locally.");
            });
        }, hardware: true, primary: true);
        var import = ActionButton("Import JSON", (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Yunzii profile (*.json)|*.json", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) OpenProfile(dialog.FileName);
        });
        actions.Children.Add(Field("Profile name", name));
        foreach (var button in new[] { backup, import })
        {
            button.VerticalAlignment = VerticalAlignment.Bottom;
            button.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(button);
        }
        Add(local, actions, 10);
        var files = ListLocalProfiles();
        if (files.Length > 0)
        {
            var list = new ListBox
            {
                ItemsSource = files, DisplayMemberPath = nameof(FileInfo.Name), MaxHeight = 150
            };
            list.MouseDoubleClick += (_, _) =>
            {
                if (list.SelectedItem is FileInfo selected) OpenProfile(selected.FullName);
            };
            Add(local, list, 13);
            var open = ActionButton("Open selected profile", (_, _) =>
            {
                if (list.SelectedItem is FileInfo selected) OpenProfile(selected.FullName);
            });
            open.HorizontalAlignment = HorizontalAlignment.Left;
            Add(local, open, 8);
        }
        else
            Add(local, Text("Your local backups will appear here.", 13, Palette.Muted), 12);

        Add(page, Card(local), 13);
        if (openProfile is not { } loaded) return page;

        var selectedPanel = Section(loaded.Name);
        Add(selectedPanel, Text($"GearHub model {loaded.ModelId}   •   Profile format {loaded.Version}", 12, Palette.Muted), 6);
        var export = ActionButton("Export JSON", (_, _) =>
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Yunzii profile (*.json)|*.json", FileName = ProfileFiles.FileStem(loaded.Name) + ".json",
                AddExtension = true, DefaultExt = ".json", OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;
            try { ProfileFiles.Save(dialog.FileName, loaded); SetStatus("Profile exported."); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { SetStatus(error.Message, Palette.Error); }
        });
        var restore = ActionButton("Restore to active profile", async (_, _) =>
        {
            if (state is not { } current) return;
            if (MessageBox.Show(this,
                $"Replace the active keymaps, lighting and settings in Profile {current.Profile + 1}, and update the shared macro bank?",
                "Restore keyboard profile", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await Work("Restoring keyboard profile…", device => device.Restore(loaded, current.Profile), next =>
            {
                if (loaded.PerKey is { } colors)
                {
                    activePattern = (Rgb[])colors.Clone();
                    colors.CopyTo(pattern, 0);
                    patternEdited = false;
                }
                macro = null;
                savedMacro = null;
                ApplyState(next);
                SetStatus("Profile restored to the keyboard.");
            });
        }, hardware: true, primary: true);
        var fileActions = new WrapPanel();
        export.Margin = new Thickness(0, 0, 8, 0);
        fileActions.Children.Add(export);
        fileActions.Children.Add(restore);
        Add(selectedPanel, fileActions, 13);
        Add(page, Card(selectedPanel), 13);
        return page;
    }

    private void OpenProfile(string path)
    {
        try
        {
            openProfile = ProfileFiles.Load(path);
            BuildPage();
            SetStatus("Profile loaded. Restore it to apply the settings.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or FormatException)
        {
            SetStatus($"Could not open profile. {error.Message}", Palette.Error);
        }
    }

    private static FileInfo[] ListLocalProfiles()
    {
        try
        {
            return new DirectoryInfo(ProfileFiles.DirectoryPath).EnumerateFiles("*.json")
                .OrderByDescending(file => file.LastWriteTimeUtc).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
