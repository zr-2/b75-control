using System.IO;
using System.Text.Json;
using System.Windows;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--probe", var path])
            return Probe(path);

        var application = new Application
        {
            ThemeMode = ThemeMode.System,
            ShutdownMode = ShutdownMode.OnMainWindowClose
        };
        return application.Run(new MainWindow());
    }

    private static int Probe(string path)
    {
        string report;
        int exitCode;
        try
        {
            report = ReadDeviceReport();
            exitCode = 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            report = error.Message;
            exitCode = 1;
        }

        try
        {
            File.WriteAllText(path, report);
            return exitCode;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"Could not write the keyboard report. {error.Message}");
            return 1;
        }
    }

    private static string ReadDeviceReport()
    {
        using var board = WindowsHid.Connect(WindowsHid.FindWiredPaths())
            ?? throw new IOException("Connect the B75 Pro in wired mode.");
        var state = board.ReadState();
        var report = new Dictionary<string, object>
        {
            ["model_id"] = state.Identity.ModelId,
            ["firmware"] = $"0x{state.Identity.FirmwareRevision:X4}",
            ["profile"] = state.Profile + 1,
            ["lighting"] = state.Lighting,
            ["settings"] = state.Settings,
            ["base_mapped"] = state.Base.Count(action => action != default),
            ["fn_mapped"] = state.Function.Count(action => action != default),
            ["macro_slot_50_empty"] = board.ReadMacro(GearHub.MacroCount - 1).All(value => value == 0)
        };
        return JsonSerializer.Serialize(report, ProfileFiles.Format);
    }
}
