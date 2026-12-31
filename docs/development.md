# Development and diagnostics

## Project structure

| Directory | Responsibility |
| --- | --- |
| [`windows/Desktop`](../windows/Desktop) | Native WPF interface, Windows HID transport, and embedded keyboard layouts |
| [`windows/Core`](../windows/Core) | GearHub protocol, configuration validation, and version 1 JSON profiles |
| [`windows/Tests`](../windows/Tests) | Protocol and profile checks with an in-memory HID device |

## Run the checks

With the .NET 10 SDK installed, run this command from the repository root. The checks cover packet encoding, lighting, keymaps, macros, and profile compatibility.

```powershell
dotnet run --project windows/Tests/Yunzii.Tests.csproj -c Release
```

## Read a diagnostic report

Publish the app using the command in the [README](../README.md#build-and-run). Connect one B75 Pro in wired USB mode, then run the diagnostic from the repository root.

```powershell
$probe = Start-Process -FilePath .\target\b75-control-win-x64\B75.Control.exe -ArgumentList '--probe', 'keyboard-report.json' -Wait -PassThru
$probe.ExitCode
Get-Content -LiteralPath .\keyboard-report.json
```

The command reads the model, firmware, current profile, lighting, and device settings. It also reports mapped-key counts and whether macro slot 50 is empty. Exit code `0` indicates a JSON report. Exit code `1` indicates an error. Review the report before sharing it.

## Hardware verification

| Field | Observed value |
| --- | --- |
| VID and PID | `3151:4015` |
| HID usage page and usage | `0xFFFF` and `0x0002` |
| USB interface number | `2` |
| Device manufacturer and product | `ROYUAN` and `YUNZII B75 PRO` |
| GearHub model ID | `1882` (`0x075A`) |
| Firmware revision | `0x0103` |

| Query | First eight request bytes | First eight reply bytes |
| --- | --- | --- |
| Identify `0x8F` | `8F 00 00 00 00 00 00 70` | `8F 5A 07 00 00 00 00 70` |
| Read revision `0x80` | `80 00 00 00 00 00 00 7F` | `80 03 01 00 00 00 00 7F` |

A feature payload is 64 bytes. Windows HID calls use a 65-byte buffer with a leading zero for report ID 0. In these requests, byte 7 is `0xFF` minus the low byte of the sum of bytes 0 through 6. In the replies, the little-endian model ID and firmware revision start at byte 1. [GearHub device registry](https://qmk.top/assets/json/webdriver-supported-devices.BO6e7UZ3.json) [GearHub protocol reference](https://github.com/dniminenn/sharkfin/blob/master/docs/PROTOCOL.md)
