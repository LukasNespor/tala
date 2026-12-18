# Tala

Push-to-talk dictation for Windows: hold Ctrl+Alt, speak, release. Azure Speech transcribes the audio, an LLM optionally cleans it up, and the text is pasted into the active window.

## Requirements

- Windows 10 or 11 and the .NET 10 SDK (building on Linux works too, `EnableWindowsTargeting` is set; the app runs only on Windows).
- An Azure AI Foundry (AIServices) resource: its key and region serve Azure Speech, and a chat deployment (default `gpt-6-luna`) serves the optional correction.

## Structure

```
src/Tala.Core          net10.0, no UI, no Windows dependencies: pipeline, platform interfaces, Azure providers, SQLite statistics
src/Tala.App           net10.0-windows, WPF: keyboard hook, text injection, NAudio, DPAPI, overlay, tray, main window, theme
tools/Tala.Bench       console: compares correction models on transcripts stored in stats.db
tests/Tala.Core.Tests  xUnit tests of the pipeline, hotkey chord and settings with fake implementations
```

Flow: `IHotkeySource` (Windows: `LowLevelKeyboardHook`) → `DictationPipeline.BeginRecording` → audio streams into `ITranscriptionSession` while the keys are held → `EndRecordingAsync` → `ITextCorrector` → `ITextInjector` → `IStatsRepository`.

Everything the operating system provides goes through interfaces in `Tala.Core/Abstractions` (`IAudioCapture`, `IHotkeySource`, `ITextInjector`, `ISecretProtector`), and the hotkey logic works with the platform-neutral `Key` enum. Only Windows implementations exist.

## Build and run

```powershell
dotnet build
dotnet test
dotnet run --project src/Tala.App
```

The first start creates an empty `%AppData%\Tala\settings.json` and opens the Settings page, where you enter the endpoint and API key. The "Save and restart" button writes the settings and restarts the app. Other changes to `settings.json` take effect after a restart.

## Install and update

```powershell
.\scripts\Install-Tala.ps1
```

Builds Release into a temporary folder, stops a running Tala (including a development instance from `dotnet run`), replaces the contents of `%LocalAppData%\Programs\Tala`, creates a Start menu shortcut, registers start at sign-in (`HKCU\...\CurrentVersion\Run`, value `Tala`) and starts the installed version. The same command updates an existing installation. If the build fails, the installed version stays unchanged. No administrator rights are needed.

Switches: `-NoAutostart` (turns off start at sign-in), `-NoStart`, `-Uninstall` (removes the program, shortcut and autostart). The script never touches `%AppData%\Tala` (settings, statistics).

## Settings (`%AppData%\Tala\settings.json`)

Endpoint, API key, region, domain terms and the hotkey are set in the app. The file contains only values that differ from the defaults. Everything else can be added by hand; the defaults are:

```json
{
  "Hotkey": { "Keys": ["Ctrl", "Alt"], "Suppress": false },
  "MinRecordingMs": 300,
  "ProcessingTimeoutSeconds": 30,
  "AzureSpeech": { "Region": "swedencentral", "Key": "...", "Language": "cs-CZ", "PhraseList": [] },
  "AzureOpenAi": { "Endpoint": "https://<resource>.openai.azure.com", "ApiKey": "..." },
  "Correction": { "Enabled": true, "Deployment": "gpt-6-luna", "ReasoningEffort": "none", "MinWords": 3 },
  "Injection": { "KeepTextInClipboard": true, "ClipboardRestoreDelayMs": 250, "AppendTrailingSpace": true },
  "Stats": { "StoreText": false, "TypingWpm": 40 },
  "Pricing": { "Currency": "$", "TranscriptionPerAudioHour": 1.00, "CorrectionInputPerMillionTokens": 0.10, "CorrectionOutputPerMillionTokens": 0.50 }
}
```

- `AzureSpeech.Key`: the key of an Azure AI Foundry (AIServices) resource and its region are enough, no separate Speech resource is needed. The same key is used for Azure OpenAI. It is entered in the app and stored encrypted (DPAPI).
- `AzureSpeech.PhraseList`: domain terms (product names, abbreviations) that recognition should prefer. Correction receives them too.
- `Hotkey.Keys`: keys held together, default Ctrl+Alt (side and order do not matter). Names: `Ctrl`, `Alt`, `Shift`, `Win` or `Meta` (a specific side as `LCtrl`, `RAlt`...), `F1` to `F24`, `Space`, `CapsLock`, `ScrollLock`, `Pause`, `Insert`, `Apps`. Numeric virtual-key codes are not accepted, the names are platform neutral. Pressing another key while holding (Ctrl+Alt+T) ends the recording, so shortcuts keep working. AltGr (right Alt on Czech and other layouts) does not trigger the chord. `Suppress` applies to a single key only.
- `Injection.KeepTextInClipboard`: the dictated text stays in the clipboard after pasting, so it can be pasted again with Ctrl+V when the focus was not in a text field. `false` restores the original clipboard text after `ClipboardRestoreDelayMs`.
- `Pricing`: price list for the cost estimates in the overview. The defaults match the public Azure price list as of 2026-12-18 (Azure Speech real-time Standard, GPT-6 Luna Global, short context). Adjust them for Data Zone deployments or another currency.
- `ReasoningEffort`: GPT-6 Luna accepts `none`, `low`, `medium`, `high`, `xhigh` (`minimal` returns HTTP 400). `null` means the parameter is not sent.

## Comparing correction models

`tools/Tala.Bench` sends transcripts from `stats.db` (requires `Stats.StoreText: true`) to one or more deployments and measures latency. It takes the endpoint, key and prompt from `settings.json`.

```powershell
dotnet run --project tools/Tala.Bench -- --models gpt-6-luna:none,gpt-6-luna:low --runs 3 --last 10 --out bench.md
```

The report contains transcripts and model outputs, so do not commit it.

## Overlay

A dark pill, the same in the light and dark theme, by default at the bottom center of the primary monitor. It never takes focus, so the text is pasted where you were typing. The pill is as wide as its content and stays centered in a window of fixed size.

| State | Shows |
|---|---|
| Idle | dimmed grey dot |
| Recording | pulsing red dot, level bars that follow the microphone every frame, elapsed time |
| Transcribing, Correcting | spinner and the step name |
| Done | green check and "Pasted" for 1.2 s; an amber warning with the reason when correction failed or nothing was recognized |
| Error | coral warning with the error text (full text in the tooltip) for 4 s |

## Main window and statistics

Statistics are stored in SQLite in `%AppData%\Tala\stats.db`, table `sessions`. Latency is measured from key release until Ctrl+V is sent. Restoring the original clipboard (only with `KeepTextInClipboard: false`) runs afterwards in the background and is not counted.

The main window opens with a double click on the tray icon (or "Open Tala" in its menu). Navigation on the left leads to four pages, and a status card under it shows whether dictation is ready and which keys to hold:

- **Overview:** words, time saved and speaking pace for a period, latency and errors, estimated costs of transcription (audio sent × price per hour) and correction (tokens reported by the API × price per million), and the 5 most recent dictations.
- **History:** dictations with their text, newest first, grouped by day, with copy, delete text (the numbers stay in the statistics) and the original transcript when correction changed it. Requires storing texts.
- **Diagnostics:** medians of transcription and correction latency, the 95th percentile of the total, and a table with latency, tokens, provider and errors of each dictation.
- **Settings:** endpoint, API key (one Foundry key for Speech and OpenAI, stored encrypted), region, domain terms, hotkey, connection test, storing texts (applies immediately), resetting the overlay position, links to `settings.json` and the data folder. Other values live only in `settings.json`.

Minimizing hides the window to the tray; closing it keeps the app running. The window remembers its position and size (`Window` in `settings.json`).

## Theme and icon

The main window follows the Windows light or dark app mode and switches while running. Colors are tokens in `src/Tala.App/Theme/Tokens.Light.xaml` and `Tokens.Dark.xaml` (the same keys in both), shared styles in `Styles.xaml`, stroke icons in `Icons.xaml`, and `ThemeManager` swaps the token dictionary. No colors are hard-coded in the main window.

The app icon (`src/Tala.App/Assets/tala.ico`), a white microphone on a blue rounded square, is generated by `scripts/New-TalaIcon.ps1`.

## Known limitations

- Keys in `settings.json` are encrypted with DPAPI under the user account (`"dpapi:…"`). A file copied to another machine or account does not work; enter the key again in Settings. A key pasted into the file as plain text is encrypted on the next start.
- The hook and pasting do not work in windows running as administrator (UIPI) unless Tala runs elevated too.
- By default the dictated text replaces the clipboard content. With `KeepTextInClipboard: false` only text is backed up and restored, images and files in the clipboard are lost.
- The overlay can be dragged anywhere, including another monitor. Its position is saved to `settings.json` (`Overlay.X`, `Overlay.Y`, physical pixels). The tray menu or Settings move it back to the default place. A click on the overlay does not fall through to the window below, but focus stays in the original window.
- Transcription uses Azure Speech only. Another provider would be another implementation of `ISpeechToText`.
- Windows only. Another platform would need its own app project with implementations of the interfaces in `Tala.Core/Abstractions`; on Wayland, pasting into other apps may be limited to `InjectionResult.CopiedToClipboard`.
