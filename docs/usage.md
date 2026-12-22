# Using Tala

## Main window

The main window opens with a double click on the tray icon (or "Open Tala" in its menu). Navigation on the left leads to four pages, and a status card under it shows whether dictation is ready and which keys to hold:

- **Overview:** words, time saved and speaking pace for a period, latency and errors, estimated costs of transcription (audio sent × price per hour) and correction (tokens reported by the API × price per million), and the 5 most recent dictations.
- **History:** dictations with their text, newest first, grouped by day, with copy, delete text (the numbers stay in the statistics) and the original transcript when correction changed it. Requires storing texts.
- **Diagnostics:** medians of transcription and correction latency, the 95th percentile of the total, and a table with latency, tokens, provider and errors of each dictation.
- **Settings:** Azure OpenAI endpoint (for correction), API key (one Foundry key for Speech and OpenAI, stored encrypted), region, recognition language and model, AI correction on or off (applies immediately), domain terms, correction prompt, hotkey, connection test, storing texts (applies immediately), resetting the overlay position, links to `settings.json` and the data folder. Other values live only in `settings.json`.

Minimizing hides the window to the tray; closing it keeps the app running. The window remembers its position and size (`Window` in `settings.json`).

## Tray menu

"AI correction" (also a switch on the Settings page) turns the correction on or off; the change is saved and applies to the next dictation. Without it the transcript from Azure Speech is pasted as it is, so the text appears sooner but keeps recognition errors. Settings keeps the correction prompt and endpoint editable either way. The toggle is refused while a dictation is in progress. Past correction costs and latencies stay in the statistics.

The menu also opens the main window, resets the overlay position and exits the app.

## Overlay

A dark pill, the same in the light and dark theme, by default at the bottom center of the primary monitor. It never takes focus, so the text is pasted where you were typing. The pill is as wide as its content and stays centered in a window of fixed size.

| State | Shows |
|---|---|
| Idle | dimmed grey dot |
| Recording | pulsing red dot, level bars that follow the microphone every frame, elapsed time |
| Transcribing, Correcting | spinner and the step name |
| Done | green check and "Pasted" for 1.2 s; an amber warning with the reason when correction failed or nothing was recognized |
| Error | coral warning with the error text (full text in the tooltip) for 4 s |

Drag the overlay with the mouse to move it, also to another monitor. The position is saved; the tray menu or Settings move it back. A click on the overlay does not fall through to the window below, but the focus stays in the original window.

## Statistics

Statistics are stored in SQLite in `%AppData%\Tala\stats.db`, table `sessions`. Latency is measured from key release until Ctrl+V is sent. Restoring the original clipboard (only with `KeepTextInClipboard: false`) runs afterwards in the background and is not counted.

## Limitations

- Keys in `settings.json` are encrypted with DPAPI under the user account (`"dpapi:…"`). A file copied to another machine or account does not work; enter the key again in Settings. A key pasted into the file as plain text is encrypted on the next start.
- The hook and pasting do not work in windows running as administrator (UIPI) unless Tala runs elevated too.
- By default the dictated text replaces the clipboard content. With `KeepTextInClipboard: false` only text is backed up and restored, images and files in the clipboard are lost.
- Transcription uses Azure Speech only. Another provider would be another implementation of `ISpeechToText`.
- Windows only. Another platform would need its own app project with implementations of the interfaces in `Tala.Core/Abstractions`; on Wayland, pasting into other apps may be limited to `InjectionResult.CopiedToClipboard`.
