# Tala

Push-to-talk dictation for Windows: hold Ctrl+Alt, speak, release. Azure Speech transcribes the audio, an LLM optionally cleans it up, and the text is pasted into the active window.

![Overview: words dictated, time saved, latency and estimated cost](assets/overview.png)

## Requirements

- Windows 10 or 11 and the .NET 10 SDK.
- An Azure subscription and the [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) for the setup script.

## Set up Azure

```powershell
az login
.\scripts\New-TalaFoundry.ps1
```

Creates the Foundry resource with the model deployment and prints the endpoint, key and region. Details and the manual steps are in [Azure setup](docs/azure.md).

## Install

```powershell
.\scripts\Install-Tala.ps1
```

Builds Tala, installs it into `%LocalAppData%\Programs\Tala`, adds a Start menu shortcut and start at sign-in, and starts it. Run the same command to update, or with `-Uninstall` to remove it. No administrator rights are needed.

On the first start the Settings page opens: enter the endpoint, API key and region, then press **Save**. The key is stored encrypted.

## Use

Hold **Ctrl+Alt**, speak, release. The overlay at the bottom of the screen shows recording and processing, and the text is pasted where your cursor is. It also stays in the clipboard, so Ctrl+V pastes it again if the focus was elsewhere.

Double-click the tray icon to open the overview, history, diagnostics and settings. In Settings you choose the recognition model (Standard or MAI-Transcribe, a preview offered only in some regions) and the language, and edit the correction prompt; saving applies the changes at once. "AI correction" in the tray menu turns the correction off for faster, unpolished text. Diagnostics shows the latency of each step after the key is released:

![Diagnostics: transcription and correction latency per dictation](assets/diagnostics.png)

## Limitations

- Pasting does not work into apps running as administrator unless Tala runs elevated too.
- The dictated text replaces the clipboard content.
- Windows only, transcription only through Azure Speech.

## More

- [Azure setup](docs/azure.md): what the Foundry resource contains, the setup script, the portal steps
- [Using Tala](docs/usage.md): main window, overlay, statistics
- [Configuration](docs/configuration.md): `settings.json` and its defaults
- [Development](docs/development.md): structure, build, install script, theme, benchmark
