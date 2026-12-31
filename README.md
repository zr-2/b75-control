# B75 Control

A native Windows utility for configuring the Yunzii B75 Pro keyboard over wired USB. B75 Control uses C#, WPF, and .NET 10.

## Compatibility

| | Supported |
| --- | --- |
| Windows | Windows 11, x64. Mica and Acrylic require Windows 11 22H2 or later and system transparency. |
| Keyboard | Yunzii B75 Pro in wired USB mode, USB ID `3151:4015` |
| GearHub model IDs | `1882`, `1887`, and `1888`. Hardware verification used model `1882` with firmware `0x0103`. |

## Build and run

Install the .NET 10 SDK, then run the following PowerShell commands from the repository root. [.NET downloads](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
dotnet publish windows/Desktop/Yunzii.Desktop.csproj -c Release -r win-x64 --self-contained -p:DebugType=embedded -o target/b75-control-win-x64
.\target\b75-control-win-x64\B75.Control.exe
```

Connect one B75 Pro by USB and select wired mode on the keyboard. Keep the published folder together. It contains the .NET Desktop Runtime, and the app runs with standard user privileges.

## Configure the keyboard

| Page | Controls |
| --- | --- |
| **Lighting** | Choose an onboard effect, color, brightness, and speed. Live sync applies settled effect edits automatically. **Backlight on** controls power independently. In **Per-Key** mode, paint keys and choose **Save pattern to device**. |
| **Keymap** | Remap the Base and Fn layers of the active onboard profile. Select one or more keys, choose an action, then select **Save to device**. You can also remap the knob’s rotation directions. |
| **Macros** | Record or edit one of 50 onboard slots, adjust its event delays, and save it. Assign the saved macro from the Keymap action picker. |
| **Settings** | Adjust debounce, Windows-key lock, Win/Mac mode, host OS detection, WASD swap, and wireless sleep timers. Use **Appearance** to choose Mica, Acrylic, or Solid. |
| **Profiles** | Switch among three onboard profiles and back up or restore keymaps, lighting, settings, and the shared macro bank using JSON files. Local backups are stored in `%LOCALAPPDATA%\Yunzii B75 Pro\Profiles`. |

On the keyboard canvas, drag to select a group, Shift-click to select a range, or Ctrl-click to toggle individual keys. Physical keys animate when the app has focus. The onscreen knob follows volume events from the wired keyboard.

The firmware exposes per-key color uploads. The editor starts with a blank paint canvas in a new session. A JSON backup includes a per-key pattern when the app has one available. Polling rate is outside the settings exposed by this controller.

## Development and diagnostics

See the [development guide](docs/development.md) for project structure, tests, and the read-only USB diagnostic.
