# GEEKOM FAN Control

[日本語](README.md) | **English**

A system-tray tool that switches the PC's two fans between a temperature curve, manual speed and the EC's own control.
It reads and writes the registers of the EC (the chip that drives the fans) directly.

<p>
  <img src="docs/images/main-en.png" width="420" alt="Standard widget (dark)">
  <img src="docs/images/compact-dark-en.png" width="320" alt="Compact widget (dark)">
</p>

> **Use at your own risk.** Running the fans too slowly raises component temperatures and can cause damage or shorten their life.
> The author accepts no liability for any damage arising from the use of this software.

> **This is an unofficial tool.** It was made by an individual and is not affiliated with, endorsed, warranted or supported by GEEKOM.
> Please do not contact GEEKOM about this software.
> GEEKOM is a trademark or registered trademark of its owner. Other company and product names are trademarks or registered trademarks of their respective owners.

---

## Features

- Live fan speed, duty and control temperature for both fans
- Four modes (Auto / Silent / Performance / Custom), one click to switch
- Edit the temperature curve by dragging its points; in Custom, choose Auto / Curve / Manual per fan
- Emergency 100% (all fans to 100% when a set temperature is reached)
- Standard and compact widgets, dark / light theme, frosted-glass background, Japanese / English UI
- Stays in the system tray; optional start at sign-in

## Tested hardware

- **It has only been tested on the GEEKOM A9 Mega.**
- It has not been tested on any other model. On a model whose EC registers are laid out differently, it may write to the wrong
  registers and cause unexpected behaviour or damage (the model is not checked at startup).

## Requirements

- Windows 11 (64-bit) — tested
- Windows 10 (64-bit, version 1809 or later) — **not tested**.
  The window background uses a Windows 11 feature (frosted glass), so on Windows 10 it is shown opaque.
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)
  - If it is missing, Windows asks you to download it the first time the app starts.
- Administrator rights (needed to access the EC)

## Installation

1. Run `GeekomFanControl-<version>-setup.exe` (administrator rights are required).
2. Accept the licence agreement (MIT License); the app is installed to `C:\Program Files\GeekomFanControl`.
3. If you leave "Launch" ticked on the last page, the app starts with administrator rights.
   After that, start it from "GEEKOM FAN Control" in the Start menu. If it says "Administrator rights are required.", press "Restart as admin".

- If the .NET 10 Desktop Runtime is missing, the installer asks whether to open its download page.
- To update, run the newer installer the same way (a running app is closed automatically and the fans go back to EC automatic control).
- The install folder cannot be changed. Start at sign-in launches the exe with administrator rights, so if it lived in a folder
  your normal account can write to, another program could replace the exe or `inpoutx64.dll` and gain administrator rights.

> **Using the zip edition:** put the folder somewhere **only administrators can write to**, such as `C:\Program Files\`,
> and start it with right-click on `FanControl.exe` → "Run as administrator". Do not turn on "Start at sign-in"
> while it is still in your Downloads folder or on the desktop (for the reason above).

### Warnings on first start

- The software (including the installer) is not code-signed, so you will see "Windows protected your PC" (SmartScreen)
  and "Publisher: Unknown" in User Account Control.
  Only if you trust where you got it from, choose "More info" → "Run anyway".

### Checking the download (SHA-256)

Instead of a code signature, the SHA-256 hashes of the release files are published as `SHA256SUMS.txt` on the download page.
You can check that a downloaded file has not been tampered with in PowerShell (use the name of the file you downloaded; it is OK if the value shown matches `SHA256SUMS.txt`):

```powershell
Get-FileHash .\GeekomFanControl-2.1.0-setup.exe -Algorithm SHA256
```

## First-time setup (choosing the I/O port)

The app talks to the EC through the port chosen under "I/O port" in the Settings tab. Before you start using it, check that the right port for your PC is selected.

1. Start the app with administrator rights.
2. Press ∨ at the bottom right of the standard widget to open the details, then choose the "Settings" tab
   (with the compact widget: menu (…) → "Open settings").
3. Use ‹ › next to "I/O port" to choose the port that matches your PC.

   | Choice | For |
   |---|---|
   | `0x662 / 0x666  AMD` | **GEEKOM A9 Mega (default)** and other PCs with an AMD CPU |
   | `0x62 / 0x66  Intel` | The usual port on PCs with an Intel CPU |
   | `0x68 / 0x6C` | A fallback for PCs that answer on neither of the above |

4. Press "Reconnect".
5. When the fan speeds and the temperature appear, you are done. The chosen port is saved and used from then on.
   If it says "The EC is not responding (…). Check the I/O port in Settings.", go back to step 3, choose another port and press "Reconnect" again.

<img src="docs/images/settings-en.png" width="380" alt="I/O port in the Settings tab (the top row)">

> On the GEEKOM A9 Mega the default (`0x662 / 0x666  AMD`) works as is.
> No other model has been tested. If no port answers, or the values shown are clearly wrong, do not use the app on that model
> (see "Tested hardware").

## Privacy

- The app makes **no network connections at all**. It collects no usage data and sends nothing anywhere.
- Settings and logs are stored only on this PC (see "Files it writes").
- The one exception: if the .NET runtime is missing, the installer asks and then opens Microsoft's download page in your browser.

## Usage

Hover over any item to see an explanation. (The screenshots below show the English UI; switch the language in the Settings tab.)

### Standard widget

Shows fan speeds, the temperature and the mode buttons. Press ∨ at the bottom right to open the curve and settings.

| Mode | What it does |
|---|---|
| **Auto** | The EC's (the PC's) own control |
| **Silent** | Quiet (50% at most) |
| **Performance** | Cooling first |
| **Custom** | Choose Auto / Curve / Manual for each fan |

<p>
  <img src="docs/images/curve-en.png" width="380" alt="Curve / Custom tab">
  <img src="docs/images/settings-en.png" width="380" alt="Settings tab (light theme)">
</p>

| Where | What |
|---|---|
| Curve / Custom tab (left image) | Edit the temperature curve (drag the points), choose the sensor the curve follows, set each fan in Custom |
| Settings tab (right image) | I/O port (see "First-time setup"), hysteresis, temperature averaging, emergency 100% temperature, widget (standard / compact), theme, language (日本語 / English), background transparency, start at sign-in, activity log, etc. |
| × button | Hides the app to the tray (it keeps running) |
| Tray icon | Left-click: show / hide. Right-click: menu (mode, settings, exit) |
| Start at sign-in | Because it starts the app with administrator rights, it cannot be turned on for an exe in a folder non-administrators can write to (Downloads, the desktop, etc.) |

### Compact widget

Set "Widget" to "Compact" in the Settings tab to keep only a small widget with the fan status, the mode icons and a menu (…).

<p>
  <img src="docs/images/compact-dark-en.png" width="320" alt="Compact widget (dark)">
  <img src="docs/images/compact-light-en.png" width="320" alt="Compact widget (light)">
</p>

- The mode icons are, from the left, Auto / Silent / Performance / Custom.
- Press **…** or **right-click** the widget to open the menu.
  - "Open settings" opens the curve and settings in a separate window. Collapsing it (∧) or pressing × closes that window.
  - "Switch to standard widget" brings the standard widget back.

<img src="docs/images/compact-menu-en.png" width="320" alt="Compact widget menu">

- When the app runs without administrator rights, a red **!** appears to the right of the Custom icon, with
  "Administrator rights are required." just above it. Press either one to restart as administrator.

<img src="docs/images/compact-elevate-en.png" width="320" alt="Running without administrator rights">

### Safety behaviour

- **Emergency 100%**: when the control temperature reaches the set value, all fans run at 100% whatever the mode.
- **On exit**: "Exit" in the tray menu and Windows shutdown both hand the fans back to EC automatic control before the app ends.

## Cautions

### If the app is killed or crashes

- If an unexpected error occurs inside the app, it hands the fans back to EC automatic control before exiting
  (details are written to `%APPDATA%\GeekomFanControl\crash.log`).
- **If the app is killed (for example from Task Manager), the fans stay at the last speed it set.**
  Under load that may not be enough cooling, so start the app again and "Exit" it, or restart the PC.
- Emergency 100% does not work while the app is not running.

### About the inpoutx64 driver

- The app uses the bundled `inpoutx64.dll` (InpOut32/64) to access the EC.
  On first start it registers the kernel driver `inpoutx64.sys` with Windows, which is then **loaded automatically every time the PC starts**.
- While that driver is loaded, **even programs without administrator rights** can access any I/O port and physical memory
  (on the GEEKOM A9 Mega, a non-administrator process was confirmed to be able to open the driver; InpOut's ReadMe also
  says that once installed it can be used without administrator rights).
  Malicious software on the PC could use this as a foothold to gain administrator or kernel privileges.
  The manufacturer's EC tool (EC_Assistant) uses the same inpoutx64.
- Because of this:
  - antivirus software may detect and block it as a "vulnerable driver" or "hacking tool"
  - on PCs with "Core isolation → Memory integrity" or the "Microsoft Vulnerable Driver Blocklist" turned on, Windows may refuse to load the driver (the app then cannot control the fans)
- Turning these protections off lowers the security of the whole PC. Whether to do so is your decision, made with the risks in mind.

### Other fan-control software

- Running it alongside other software that drives the EC (such as the manufacturer's tool) makes them overwrite each other's settings. Do not use them together.

## Files it writes

| What | Where |
|---|---|
| Settings | `%APPDATA%\GeekomFanControl\settings.json` |
| Error log | `%APPDATA%\GeekomFanControl\crash.log` |
| Activity log (only if turned on in Settings) | `logs` next to the exe (or `%APPDATA%\GeekomFanControl\logs` if that is not writable). One file per day (about 10 MB at most), last 3 days kept |

## Uninstalling

### Installed with the installer

Uninstall "GEEKOM FAN Control" from Windows "Settings → Apps → Installed apps".

- It closes the running app (the fans go back to EC automatic control) and removes the start-at-sign-in task and the activity logs.
- You are asked separately whether to delete the settings file and the inpoutx64 driver (both default to "No").
  If other software (such as the manufacturer's EC tool) uses inpoutx64, do not delete the driver.

### Zip edition

1. Turn off "Start at sign-in" in the Settings tab.
2. Exit the app from the tray menu (the fans go back to EC automatic control).
3. Delete the app folder.
4. To remove the settings, delete the `%APPDATA%\GeekomFanControl` folder.
5. To remove the inpoutx64 driver, run the following in PowerShell opened as administrator, then restart the PC.
   Do not remove it if other software uses inpoutx64.

   ```powershell
   sc.exe delete inpoutx64
   ```

   After restarting, delete `C:\Windows\System32\drivers\inpoutx64.sys`.

To remove start at sign-in by hand (for example if you deleted the folder before step 1), run this in PowerShell opened as administrator:

```powershell
schtasks.exe /Delete /TN GeekomFanControl /F
```

## Reporting problems

Please include:

- the app version (bottom right of the Settings tab, or at the top of the tray menu)
- `%APPDATA%\GeekomFanControl\crash.log` (if there is one)
- if possible, an activity log (Settings tab → turn on "Record activity log", reproduce the problem → "Folder")

## Changelog

### 2.1.0

- Added a compact widget (Settings tab → "Widget"): a small resident view with just the fan status, the mode icons and a menu;
  settings open in a separate window. While compact, closing the large window frees its memory.
  When started without administrator rights, a red "!" appears to the right of the Custom icon; press it (or the
  "Administrator rights are required." text just above it) to restart as administrator. Right-clicking the widget also opens the menu.
- Fixed: cancelling the UAC prompt after "Restart as admin" closed the app.
- Added "Open settings" to the tray menu. Fixed hard-to-read menu text in the dark theme.
- Added this English README (README.en.md) and screenshots.
- Security improvements
  - Start at sign-in is registered without a temporary file (its contents could otherwise have been swapped)
  - Start at sign-in can no longer be registered for an exe in a folder non-administrators can write to
  - Settings and logs in `%APPDATA%` are never written or deleted through a link (junction etc.) pointing elsewhere
  - External programs and DLLs are loaded only from fixed locations
  - Out-of-range values in the settings file no longer crash the app

### 2.0.0

- First release (installer / zip).

## License

- This software: **MIT License** — Copyright (c) 2026 hanadiru (full text in the bundled `LICENSE`)
- Bundled software:
  - **InpOut32/64 (`inpoutx64.dll`)** — MIT License
    - Copyright (c) <2003-2015> Phil Gibbons <www.highrez.co.uk>
    - Portions Copyright (c) <2000> <logix4u.net>
    - Source: https://www.highrez.co.uk/downloads/inpout32/ (identical to the file in the official binary package v1.5.0.1)
    - Full licence text: the bundled `inpoutx64-LICENSE.txt`
