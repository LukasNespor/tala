# Configuration

Settings live in `%AppData%\Tala\settings.json`. The app creates the file on the first start and writes the endpoint, API key, region, recognition language and model, domain terms, correction prompt and hotkey from its Settings page. The file contains only values that differ from the defaults. Saving there applies the settings immediately. Everything else can be added by hand and takes effect after a restart or the next Save on the Settings page.

```json
{
  "Hotkey": { "Keys": ["Ctrl", "Alt"], "Suppress": false },
  "MinRecordingMs": 300,
  "ProcessingTimeoutSeconds": 30,
  "AzureSpeech": { "Region": "swedencentral", "Key": "...", "Language": "cs-CZ", "Model": "Standard", "PhraseList": [] },
  "AzureOpenAi": { "Endpoint": "https://<resource>.openai.azure.com", "ApiKey": "..." },
  "Correction": { "Enabled": true, "Deployment": "gpt-6-luna", "ReasoningEffort": "none", "MinWords": 3 },
  "Injection": { "KeepTextInClipboard": true, "ClipboardRestoreDelayMs": 250, "AppendTrailingSpace": true },
  "Stats": { "StoreText": false, "TypingWpm": 40 },
  "Pricing": { "Currency": "$", "TranscriptionPerAudioHour": 1.00, "MaiTranscribePerAudioHour": 0.54, "CorrectionInputPerMillionTokens": 0.10, "CorrectionOutputPerMillionTokens": 0.50 }
}
```

- `AzureSpeech.Key`: the key of an Azure AI Foundry (AIServices) resource and its region are enough, no separate Speech resource is needed. The same key is used for Azure OpenAI. It is entered in the app and stored encrypted (DPAPI).
- `AzureSpeech.PhraseList`: domain terms (product names, abbreviations) that recognition should prefer. Correction receives them too.
- `AzureSpeech.Model`: the recognition model, chosen on the Settings page. `Standard` (default) is real-time recognition. `MaiTranscribeStreaming` is MAI-Transcribe-2-Streaming, an LLM-based model in public preview, served only from `swedencentral`, `centralus`, `eastus2` and `southeastasia`; it returns no lexical form, so correction gets the formatted text. It uses `AzureSpeech.Language` as a strong hint, so keep the language set to the one you speak (`cs-CZ`); with another language, speech that starts with a foreign phrase may be transcribed, or even translated, into that language.
- `Correction.SystemPrompt`, `Correction.MaiTranscribeSystemPrompt`: the correction prompts for the Standard and the MAI-Transcribe model, edited on the Settings page under Recognition (the page shows the prompt of the model selected there). Correction uses the prompt of the configured model. Standard returns the lexical form (no punctuation, numerals as words); MAI-Transcribe returns formatted text, so its prompt only fixes what is wrong and keeps colloquial forms. A prompt is stored only when it differs from its built-in Czech default, so an empty field or the default text keeps the built-in prompt and its future updates. Domain terms are appended automatically.
- `Hotkey.Keys`: keys held together, default Ctrl+Alt (side and order do not matter). Names: `Ctrl`, `Alt`, `Shift`, `Win` or `Meta` (a specific side as `LCtrl`, `RAlt`...), `F1` to `F12`, `Space`, `CapsLock`, `ScrollLock`, `Pause`, `Insert`, `Apps`. Numeric virtual-key codes are not accepted, the names are platform neutral. Pressing another key while holding (Ctrl+Alt+T) ends the recording, so shortcuts keep working. AltGr (right Alt on Czech and other layouts) does not trigger the chord. `Suppress` applies to a single key only.
- `Injection.KeepTextInClipboard`: the dictated text stays in the clipboard after pasting, so it can be pasted again with Ctrl+V when the focus was not in a text field. `false` restores the original clipboard text after `ClipboardRestoreDelayMs`.
- `Pricing`: price list for the cost estimates in the overview. Transcription is priced per model: `TranscriptionPerAudioHour` for Standard, `MaiTranscribePerAudioHour` for MAI-Transcribe (the price list has no item for the streaming model yet, 0.54 is the price of MAI-Transcribe-2 as of 2026-12-21). The defaults match the public Azure price list as of 2026-12-18 (Azure Speech real-time Standard, GPT-6 Luna Global, short context). Adjust them for Data Zone deployments or another currency.
- `ReasoningEffort`: GPT-6 Luna accepts `none`, `low`, `medium`, `high`, `xhigh` (`minimal` returns HTTP 400). `null` means the parameter is not sent.

- `Correction.Enabled`: "AI correction" in the tray menu and on the Settings page. `false` pastes the transcript without correction; Azure OpenAI is not called and the endpoint is not needed. Only `false` is stored.

Other values the app writes itself: `Overlay.X`, `Overlay.Y` (overlay position in physical pixels) and `Window` (main window position and size).
