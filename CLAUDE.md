# Tala: context for Claude Code

Push-to-talk dictation for Windows: hold keys → record → transcribe with Azure Speech → optional LLM correction → paste into the active window. A .NET rewrite of an earlier Python version (history before commit `9662928`, reference only).

Usage, settings, Azure setup and architecture are in `docs/` (`usage.md`, `configuration.md`, `azure.md`, `development.md`); `README.md` is the short entry point. This file records the decisions that are easy to break and the verified state.

## Decisions (do not change without a reason)

**Architecture**
- **.NET 10 + WPF.** Not WinUI 3 (no transparent window that never takes focus), not a Python UI (too slow).
- **`Tala.Core` has no UI and no Windows dependencies.** Everything the OS provides goes through `Tala.Core/Abstractions` (`IAudioCapture`, `IHotkeySource`, `ITextInjector`, `ISecretProtector`); Win32 code lives in `Tala.App`. `HotkeyChord` works with the neutral `Key` enum, the hook maps virtual-key codes in `WindowsKeyMap`. Only Windows is implemented; the boundary keeps other platforms possible.

**Azure**
- **One Azure AI Foundry (AIServices) resource and one key** for Speech (`SpeechConfig.FromSubscription` with key + region) and OpenAI.
- **Transcription is Azure Speech streaming only.** Batch transcription through Azure OpenAI was removed: 0.6 to 1.1 s after release instead of 0.3 s, and no lexical form.
- **The recognition model is selectable** (`AzureSpeech.Model`: `Standard` default, `MaiTranscribeStreaming`), both streaming through the Speech SDK with the same key. Only Azure services, no third-party speech providers.
- **Azure OpenAI is called with `HttpClient`, not the SDK**, through the v1 chat API (`/openai/v1/chat/completions`). GPT-6 Luna rejects `reasoning_effort: "minimal"`, so `none` is used.

**Correction**
- **Correction is an add-on.** If it fails, the Display transcript is pasted; below `Correction.MinWords` it is skipped.
- **Correction gets the lexical form** (`NBest[0].Lexical`), not Display. Display turns numerals into digits and loses Czech inflection ("za druhé" → "za 2"), which no prompt can undo. Display is not sent as a hint either: Speech splits sentences at pauses, Luna places punctuation better from the meaning.
- **The correction prompts (`DefaultPrompts`) are Czech, one per recognition model** (`Correction`, `CorrectionFormatted`), chosen by the configured model: Standard returns the lexical form, MAI-Transcribe formatted text, with which the lexical prompt made colloquial words standard and dropped words. Each prompt keeps every spoken word, including colloquial ones; it removes only non-word sounds and stutters. An English prompt normalized colloquial Czech and invented words; a "remove filler words" prompt rephrased sentences.

**Input and output**
- **The overlay never gets focus** (`WS_EX_NOACTIVATE`), otherwise the text is pasted into the wrong window. It is draggable (no `WS_EX_TRANSPARENT`); dragging uses `SetWindowPos`, not `DragMove`, whose system move loop could activate it. The position is in physical pixels (`Overlay.X/Y`).
- **The hook callback only queues work on the Dispatcher**, press and release through the same queue to keep their order. Windows removes a slow low-level hook silently.
- **Hotkey chord (default Ctrl+Alt):** the fake LCtrl from AltGr (scan code 0x21D) is ignored, otherwise typing `@` starts recording; another key while holding cancels, so Ctrl+Alt+T stays a shortcut.
- **The dictated text stays in the clipboard after pasting** (`KeepTextInClipboard = true`), so it is not lost when the focus was not in a text field.

**Settings and data**
- **`settings.json` holds only values that differ from the defaults** and is changed only through patches (`SettingsStore.Patch`), so new defaults in code take effect. Defaults contain nothing user specific.
- **The app edits only endpoint, key, region, recognition language and model, domain terms, correction prompts and hotkey** (`EditableSettings`). Saving applies them without a restart: `App.ApplySettings` reloads `settings.json` and rebuilds the pipeline and the hook, refused while a dictation is in progress. Everything else is `settings.json` only, read at startup and on Save. Incomplete settings open the Settings page instead of stopping the app.
- **Keys are encrypted with DPAPI** (CurrentUser); the stored value carries the protector's scheme as a prefix (`dpapi:`), a foreign scheme is rejected. Entra ID was rejected: `az login` and role assignments on every machine.
- **Dictated text is not stored by default** (`Stats.StoreText = false`).
- **Costs are estimates** from the `Pricing` list: audio of every dictation sent to Speech, priced per model by the model id at the end of `stt_provider`, correction tokens from the response `usage` (older records estimated in `CostEstimate`).

**UI**
- **Every color in the main window is a token** from `Theme/Tokens.Light.xaml` / `Tokens.Dark.xaml` (identical keys) through `DynamicResource`; `ThemeManager` follows `AppsUseLightTheme` and switches live. The overlay keeps fixed dark colors because it floats over any app.
- **Pack URIs into `Tala.App` include the assembly name** (`/Tala;component/...`), so another entry assembly can host the windows.
- **The overlay window has a fixed size** (widest state plus the shadow margin), so it never moves; the pill inside sizes to its content and stays centered.

## Status

- `dotnet build Tala.slnx`: 0 warnings, 0 errors; `dotnet test`: 54/54 (2026-12-18).
- Verified manually on Windows (2026-12-18): the full path Speech `cs-CZ` → `gpt-6-luna` → paste in Teams, Outlook, VS Code and a terminal; transcription ~0.3 s after release, correction 1.2 to 1.5 s, which is most of the latency. Install and update with `scripts/Install-Tala.ps1`.
- UI redesign: rendered on a Windows CI runner in both themes and checked visually. Not verified on a real desktop: live theme switch, hover and focus states, DPI scaling, overlay drag with the shadow margin, overlay over fullscreen apps.
- `MaiTranscribeStreaming` measured on real dictation (2026-12-21, `swedencentral`, 11 dictations): transcription 0.28 to 0.54 s after release (like Standard), noticeably better on technical terms (pull request, claude.md, commit, branch). It returns no lexical form: correction gets formatted text, numerals and dates may already be digits. Its streaming price is not in the price list yet. It uses `AzureSpeech.Language` as a strong hint, so it must match the spoken language: with `en-US`, Czech speech that starts with an English phrase came out entirely in English, partly translated; with `cs-CZ` it came out correctly mixed. The documentation does not say this for the Speech SDK; without a language the SDK sends `en-US`.
- `scripts/New-TalaFoundry.ps1` was run only against a fake `az` (PowerShell 7.5, 2026-12-18), not against Azure; Windows PowerShell 5.1 not tested.
- Correction output is not deterministic; whether Luna accepts `temperature` or `seed` is not tested.

## Rejected

- Post-stream refinement (`SpeechServiceResponse_PostProcessingOption = PostRefinement`): better recognition than Standard, but transcription took 1.4 to 1.9 s after release instead of 0.3 s, because Tala waits for the refined final result; no lexical form either (measured 2026-12-21).

- Realtime API streaming transcription and provider A/B tests: transcription is 0.3 s of the 1.8 s after release, correction is the rest.

## Conventions

- Everything in English (code, UI, errors, scripts, docs), except the correction prompt and Czech test data.
- No em dashes in texts.
- New pipeline behavior gets a test in `tests/Tala.Core.Tests` (fakes in `Fakes.cs`).
- A running installed Tala holds the single-instance mutex; stop it before `dotnet run`.
