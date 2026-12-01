# CtrlWheel

A paste wheel for Ctrl+V

Hold V a little longer and translucent glass circles appear around the cursor: a table, plain text, a list, or one of the last copies.

<p align="center">
  <img src="docs/screenshots/ctrlwheel_gif.gif" alt="CtrlWheel example gif" width="520" />
</p>

Author: Yury Mikhno

[![C#](https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white)](https://learn.microsoft.com/dotnet/csharp/)
[![.NET](https://img.shields.io/badge/.NET-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Windows](https://img.shields.io/badge/Windows-0078D6?style=for-the-badge&logo=windows&logoColor=white)](https://www.microsoft.com/windows)
[![macOS](https://img.shields.io/badge/macOS-000000?style=for-the-badge&logo=apple&logoColor=white)](https://www.apple.com/macos/)
[![Linux](https://img.shields.io/badge/Linux-FCC624?style=for-the-badge&logo=linux&logoColor=black)](https://kernel.org/)

---

A handy tool for Markdown files and code. A short Ctrl+V still pastes the text as usual. Everything stays on your computer and is never sent anywhere.

---

## What's inside

| Section | Description |
| --- | --- |
| As a table | Appears when the copy is a table: tabs, a Markdown table, CSV, or columns lined up with spaces. Pastes it as a table. |
| Plain text | Appears whenever the clipboard has text. Pastes that text unchanged. |
| As a list | Appears when the copy has lines or list markers. Pastes one bullet per line. |
| Recent copies | The last 10 texts copied while CtrlWheel is running, newest first. Aim at a row under the wheel and let go of V. |
| Section color | Right-click the tray icon, the item just after Sections. A round palette, like Photoshop. Select applies the color. |
| Section Transparency | The next item. On macOS the slider runs from 1% (clear glass) to 100% (opaque frost). On Windows and Linux it starts at 10%. 100% is fully opaque. OK applies it. |

A quick Ctrl+V, a password field, and shortcuts that also use Shift, Alt, or Win leave the wheel alone.

<p align="center">
  <img src="docs/screenshots/macos-wheel.png" alt="CtrlWheel on macOS with As a list selected and its paste preview open" width="329" />
</p>

<p align="center">
  <img src="docs/screenshots/macos-recent.png" alt="CtrlWheel on macOS with recent copies open, newest first" width="471" />
</p>

<p align="center">
  <img src="docs/screenshots/macos-color.png" alt="Section color: a round palette and a Select button" width="360" />
  <img src="docs/screenshots/macos-transparency.png" alt="Section Transparency on macOS, with a slider from 1% clear glass to 100% opaque frost" width="360" />
</p>

---

## Launch

### Windows 10 and 11

The same `CtrlWheel.exe` runs on Windows 10 and Windows 11. Double-click **`CtrlWheel.exe`**. No window appears: the program sits in the tray. Quit closes it.

From the first launch it starts with Windows. Turn that off in the tray, under Start with Windows.

The ready file is in [releases](https://github.com/Duneholy/ctrl_wheel/releases). A clone of the repo does not include it: build it yourself from `src/CtrlWheel`.

### macOS

On a Mac, paste is Command+V. Hold Command and V a little longer and the wheel opens. Click a section, or the center **Paste** button, to paste without letting go of the keys. The center pastes the copy in its original format. Esc closes the wheel and pastes nothing.

1. Download **`CtrlWheel-1.3.0.dmg`** from [GitHub Releases](https://github.com/Duneholy/ctrl_wheel/releases/latest). One disk image covers Apple Silicon and Intel Macs.
2. Open the disk image and run **`Install CtrlWheel.command`**. If macOS asks the first time, choose Open.
3. Turn **CtrlWheel** on under **Device management & data access** (Управление устройством и доступ к данным) and **Input Monitoring** (Мониторинг ввода). If a switch is already on from an older copy, remove that row and add `/Applications/CtrlWheel.app`.

In the tray, **Permissions → Launch at startup** shows whether CtrlWheel opens at login. Click it to open Login Items, where you can add or remove CtrlWheel.

The installer copies the app into Applications and signs that copy on this Mac. The disk image itself stays unsigned.

### Linux

You need an X11 session (or XWayland). Wayland without X11 does not hand over the global Ctrl+V key.

1. Download and unpack **`CtrlWheel-1.3.0-linux.tar.gz`** from [GitHub Releases](https://github.com/Duneholy/ctrl_wheel/releases/latest).
2. Install Python 3 with Tk and venv support, plus `xclip`. On Debian or Ubuntu, install `python3-tk`, `python3-venv`, and `xclip`.
3. Run `bash linux/run.sh` from the extracted directory.

The icon appears in the tray.

---

## Where to start

1. Launch `CtrlWheel.exe`.
2. Copy some text and hold Ctrl+V a little longer than usual.
3. Aim at a section and let go of V. Esc, or the center of the wheel, pastes nothing.
4. The highlight color changes from a right-click on the tray icon.

---

## How it's built

```
src/CtrlWheel/         # Windows 10 and 11
desktop/             # macOS, the app inside the dmg
linux/               # Linux (X11)
shared/              # shared section logic for Linux
```

Settings and a short log live in `%APPDATA%\CtrlWheel` on Windows. On macOS that is `~/Library/Application Support/CtrlWheel`, on Linux `~/.config/CtrlWheel`. The log records only what happened, never the copied text itself. Recent copies stay in memory while the program is running.

Stack: **C#**, **.NET**, **WPF**.

---

## License

[MIT](LICENSE) © Yury Mikhno, 2026
