# Configuration

Settings live in `%AppData%\Tala\settings.json`. The app creates the file on the first start and writes the endpoint, API key, region, domain terms and hotkey from its Settings page. The file contains only values that differ from the defaults. Everything else can be added by hand and takes effect after a restart.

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

Other values the app writes itself: `Overlay.X`, `Overlay.Y` (overlay position in physical pixels) and `Window` (main window position and size).
