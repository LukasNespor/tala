# Tala

Push-to-talk dictation for Windows: hold Ctrl+Alt, speak, release. Azure Speech transcribes the audio, an LLM optionally cleans it up, and the text is pasted into the active window.

## Requirements

- Windows 10 or 11 and the .NET 10 SDK.
- An Azure AI Foundry resource: its key and region for Speech, and a chat deployment (default `gpt-6-luna`) for the optional correction.

## Install

```powershell
.\scripts\Install-Tala.ps1
```

Builds Tala, installs it into `%LocalAppData%\Programs\Tala`, adds a Start menu shortcut and start at sign-in, and starts it. Run the same command to update, or with `-Uninstall` to remove it. No administrator rights are needed.

On the first start the Settings page opens. Enter the endpoint, API key and region, then press **Save and restart**. The key is stored encrypted.

## Use

Hold **Ctrl+Alt**, speak, release. The overlay at the bottom of the screen shows recording and processing, and the text is pasted where your cursor is. It also stays in the clipboard, so Ctrl+V pastes it again if the focus was elsewhere.

Double-click the tray icon to open the overview, history, diagnostics and settings.

## Limitations

- Pasting does not work into apps running as administrator unless Tala runs elevated too.
- The dictated text replaces the clipboard content.
- Windows only, transcription only through Azure Speech.

## More

- [Using Tala](docs/usage.md): main window, overlay, statistics
- [Configuration](docs/configuration.md): `settings.json` and its defaults
- [Development](docs/development.md): structure, build, install script, theme, benchmark
