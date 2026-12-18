# Tala (Windows)

Push-to-talk diktování: drž Ctrl+Alt, mluv, pusť. Přepis jde přes Azure (Speech nebo OpenAI), volitelně ho vyčistí LLM a vloží se do aktivního okna.

## Struktura

```
src/Tala.Core      net10.0, bez UI: pipeline, rozhraní, poskytovatelé Azure, SQLite statistiky
src/Tala.App       net10.0-windows, WPF: keyboard hook, overlay, tray, hlavní okno (přehled, historie, diagnostika, nastavení), NAudio, vkládání textu
tools/Tala.Bench   konzole: porovnání korekčních modelů na přepisech uložených ve stats.db
tests/Tala.Core.Tests  xUnit testy pipeline s fake implementacemi
```

Tok: `LowLevelKeyboardHook` → `DictationPipeline.BeginRecording` → audio teče do `ITranscriptionSession` už během držení → `EndRecordingAsync` → `ITextCorrector` → `ITextInjector` → `IStatsRepository`.

## Build a spuštění

```powershell
dotnet build
dotnet test
dotnet run --project src/Tala.App
```

První spuštění vytvoří `%AppData%\Tala\settings.json` s výchozími hodnotami a otevře záložku Nastavení, kde se vyplní endpoint a API klíč. Tlačítko „Uložit a restartovat“ nastavení zapíše a aplikaci restartuje. Ostatní změny v `settings.json` se projeví po restartu.

## Instalace a aktualizace

```powershell
.\scripts\Install-Tala.ps1
```

Sestaví Release do dočasné složky, ukončí běžící Talu (i vývojovou z `dotnet run`), nahradí obsah `%LocalAppData%\Programs\Tala`, vytvoří zástupce v nabídce Start, zapíše spouštění po přihlášení (`HKCU\...\CurrentVersion\Run`, hodnota `Tala`) a nainstalovanou verzi spustí. Stejný příkaz slouží k aktualizaci. Když build selže, nainstalovaná verze zůstane beze změny. Nepotřebuje práva správce.

Přepínače: `-NoAutostart` (spouštění po přihlášení vypne), `-NoStart`, `-Uninstall` (odebere program, zástupce i autostart). `%AppData%\Tala` (nastavení, statistiky) skript nemění.

## Nastavení (`%AppData%\Tala\settings.json`)

Endpoint, API klíč, region, odborné termíny a zkratka se nastavují v aplikaci. Soubor obsahuje jen hodnoty odlišné od výchozích. Zbytek se dá doplnit ručně, výchozí hodnoty jsou:

```json
{
  "Hotkey": { "Keys": ["Ctrl", "Alt"], "Suppress": false },
  "MinRecordingMs": 300,
  "ProcessingTimeoutSeconds": 30,
  "AzureSpeech": { "Region": "swedencentral", "Key": "...", "Language": "cs-CZ", "PhraseList": [] },
  "AzureOpenAi": { "Endpoint": "https://<resource>.openai.azure.com", "ApiKey": "..." },
  "Correction": { "Enabled": true, "Deployment": "gpt-6-luna", "ReasoningEffort": "none", "MinWords": 3 },
  "Injection": { "ClipboardRestoreDelayMs": 250, "AppendTrailingSpace": true },
  "Stats": { "StoreText": false, "TypingWpm": 40 },
  "Pricing": { "Currency": "$", "TranscriptionPerAudioHour": 1.00, "CorrectionInputPerMillionTokens": 0.10, "CorrectionOutputPerMillionTokens": 0.50 }
}
```

- `AzureSpeech.Key`: stačí klíč z Foundry (AIServices) a jeho region, samostatný Speech resource není potřeba. Vyplňuje se v aplikaci (Nastavení) a ukládá zašifrovaný (DPAPI).
- `Hotkey.Keys`: klávesy držené současně, výchozí Ctrl+Alt (strana nerozhoduje, pořadí také ne). Názvy: `Ctrl`, `Alt`, `Shift`, `Win` (konkrétní strana `LCtrl`, `RAlt`...), `F1` až `F24`, `Space`, `CapsLock`, `ScrollLock`, `Pause`, `Insert`, `Apps`, nebo virtual-key kód (`163`, `0xA3`): https://learn.microsoft.com/windows/win32/inputdev/virtual-key-codes. Jiná klávesa stisknutá během držení (Ctrl+Alt+T) nahrávání ukončí, aby šly dál používat zkratky. AltGr (pravý Alt na české klávesnici) kombinaci nespustí. `Suppress` platí jen pro jednu klávesu.
- `Pricing`: ceník pro odhad nákladů v Přehledu. Výchozí hodnoty odpovídají veřejnému ceníku Azure k 2026-12-18 (Azure Speech real-time Standard, GPT-6 Luna Global, krátký kontext). Pro Data Zone nebo jinou měnu je uprav.
- `ReasoningEffort`: GPT-6 Luna přijímá `none`, `low`, `medium`, `high`, `xhigh` (`minimal` vrátí HTTP 400). `null` = parametr se neposílá.

## Porovnání korekčních modelů

`tools/Tala.Bench` pošle surové přepisy ze `stats.db` (vyžaduje `Stats.StoreText: true`) do několika deploymentů a změří latenci. Endpoint, klíč a prompt bere ze `settings.json`.

```powershell
dotnet run --project tools/Tala.Bench -- --models gpt-6-luna:none,gpt-6-luna:low --runs 3 --last 10 --out bench.md
```

Report obsahuje přepisy i výstupy modelů, proto ho neukládej do repozitáře.

## Stavy overlay

| Stav | Tečka |
|---|---|
| Nečinná | šedá, ztlumená |
| Nahrávání | červená, pulzuje, ukazatel hlasitosti |
| Přepis | modrá |
| Korekce | fialová |
| Hotovo | zelená (oranžová = vloženo bez korekce nebo nic nerozpoznáno) |
| Chyba | oranžová s textem chyby |

## Statistiky

SQLite v `%AppData%\Tala\stats.db`, tabulka `sessions`. Latence se měří od puštění klávesy po odeslání Ctrl+V. Obnova původní schránky (`ClipboardRestoreDelayMs`) běží až potom na pozadí a do latence se nepočítá. Hlavní okno se otevírá dvojklikem na ikonu v trayi (nebo „Otevřít Talu“ v jejím menu) a má záložky:

- **Přehled:** souhrn za období včetně odhadu nákladů na přepis (odeslaný zvuk × cena za hodinu) a korekci (tokeny z odpovědi API × cena za milion) a 5 posledních diktátů.
- **Historie:** diktáty s textem (nejnovější nahoře), kopírování, smazání textu (čísla ve statistikách zůstanou) a původní přepis, pokud ho korekce změnila. Vyžaduje ukládání textů.
- **Diagnostika:** latence, poskytovatel a chyby jednotlivých diktátů.
- **Nastavení:** endpoint, API klíč (jeden klíč Foundry pro Speech i OpenAI, uloží se šifrovaný), region, odborné termíny (phrase list pro Speech, prompt pro přepis přes OpenAI a seznam termínů pro korekci), klávesová zkratka, ověření připojení, ukládání textů (platí hned), návrat overlay, odkazy na `settings.json` a složku s daty. Ostatní hodnoty jsou jen v `settings.json`.

Minimalizace okno schová do trayi, zavření ho zavře a aplikace běží dál. Ikona (`src/Tala.App/Assets/tala.ico`) má motiv tray ikony Python verze, generuje ji `scripts/New-TalaIcon.ps1`.

Okno používá Fluent motiv WPF podle světlého nebo tmavého režimu Windows a pamatuje si pozici a velikost (`Window` v `settings.json`).

## Známá omezení

- Klíče v `settings.json` jsou šifrované přes DPAPI pod účtem uživatele (`"dpapi:…"`). Soubor zkopírovaný na jiný stroj nebo účet proto nefunguje, klíč tam zadej znovu v Nastavení. Klíč vložený ručně jako prostý text aplikace při startu zašifruje.
- Do oken spuštěných jako administrátor hook ani vkládání nefunguje (UIPI), pokud Tala neběží elevated.
- Ze schránky se zálohuje a obnovuje jen text.
- Overlay jde přetáhnout myší kamkoli, i na jiný monitor. Pozice se uloží do `settings.json` (`Overlay.X`, `Overlay.Y`, fyzické pixely). Zpět na výchozí místo ho vrátí položka v menu tray ikony. Klik na overlay nepropadne do okna pod ním, fokus ale zůstane v původním okně.
- Detail chyb je v záložce Diagnostika hlavního okna.
- Přepis je jen přes Azure Speech. Jiný poskytovatel by byl další implementací `ISpeechToText`.
