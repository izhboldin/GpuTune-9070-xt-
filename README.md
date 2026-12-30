<img src="icon.svg" width="96" alt="GpuTune">

# GpuTune for RX 9070 XT

**English** | [Русский](README.ru.md)

A small Windows utility that restores your graphics card settings when AMD Adrenalin resets them:

- power limit;
- voltage offset (undervolt);
- fan curve;
- Zero RPM mode.

Settings are applied through ADLX, AMD's official interface included with the driver. Administrator rights are not required.

> **Important.** The values in `profile.ini` were tuned for one specific card. Even on another RX 9070 XT, −80 mV may cause game crashes and driver failures. Start with −30 to −50 mV and check stability in games. Use at your own risk.

## Requirements

- Windows 10 or 11 (64-bit)
- Radeon RX 9070 XT (the utility does not touch other cards)
- AMD driver with ADLX version 1.x (tested with 1.5)

## Installation

1. On the repository page, click **Code → Download ZIP**.
2. Extract the archive to a permanent folder, for example `C:\GpuTune`. Do not run the exe from inside the archive, and do not move the folder after setting up autostart.
3. Adjust `profile.ini` to your needs (see below).
4. Run `GpuTune.exe` and click **Yes** to apply the profile.

The program is not signed, so Windows may show a SmartScreen warning. If you do not trust the prebuilt exe, build it yourself from `GpuTune.cs` (see [Building](#building)).

The program window and log are currently in Russian. The buttons do the following:

| Button | Action |
|---|---|
| **Yes** | Apply the saved profile |
| **No** | Save the current card settings as the new profile |
| **Cancel** | Change nothing |

If `profile.ini` is missing, the window only offers to save the current settings: **Yes** saves them, **No** closes the window.

## Changing the settings

### Option 1: through Adrenalin (easier)

1. Set the values you want in AMD Adrenalin and apply them.
2. Run `GpuTune.exe`.
3. Click **No**: the utility saves the current settings as the new profile.

### Option 2: edit `profile.ini`

Open the file in Notepad:

```ini
power=-15
voltage=-80
zerorpm=0
fan=30:30, 50:45, 60:60, 65:75, 80:100
```

| Parameter | Meaning | Allowed on RX 9070 XT* |
|---|---|---|
| `power` | Power limit, % | −30 to 10 |
| `voltage` | Voltage offset, mV | −200 to 0 |
| `zerorpm` | Stop the fans when idle: `1` on, `0` off | `0` or `1` |
| `fan` | Fan curve, `temperature:speed` points (°C:%) | 25–100 °C, 30–100% |

\* The limits are reported by the driver and may differ between card models.

- The curve must have exactly 5 points, with temperature and speed in ascending order.
- Use whole numbers, with a minus sign where needed.
- If a value is out of range, the utility applies nothing and writes an error to `GpuTune.log`.

Save the file, run `GpuTune.exe` and click **Yes**.

## Autostart

1. Right-click `GpuTune.exe` → **Create shortcut** (on Windows 11, click **Show more options** first).
2. Open the shortcut's **Properties** and add a space and the word `startup` at the end of the **Target** field. It should look like this:

   ```
   C:\GpuTune\GpuTune.exe startup
   ```

   If the path contains spaces, it must be in quotes: `"C:\My Programs\GpuTune.exe" startup`.
3. Press **Win + R**, type `shell:startup` and press Enter.
4. Move the shortcut to the folder that opens.

Move the shortcut, not the exe itself. Without the word `startup`, a dialog will open every time you sign in.

After you sign in to Windows, the utility checks the settings 4 times over about 4 minutes, restores them if needed, and exits. If the settings are reset later, run `GpuTune.exe` and click **Yes**.

**To disable it:** Task Manager → **Startup apps** → GpuTune → **Disable**, or delete the shortcut from the `shell:startup` folder.

## Troubleshooting

Open `GpuTune.log` next to the exe: it shows when settings were reset, which ones, and any errors.

If the settings are reset often, the cause may be driver crashes from too aggressive an undervolt. The utility restores the settings but does not fix instability: try a voltage closer to zero, for example −50 instead of −80.

## Building

You only need the compiler built into Windows. Open Command Prompt in the folder with `GpuTune.cs` and `icon.ico`:

```bat
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /codepage:65001 /target:winexe /platform:x64 /optimize+ /win32icon:icon.ico /r:System.Windows.Forms.dll /out:GpuTune.exe GpuTune.cs
```
