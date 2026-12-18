# Tala (Windows) – kontext pro Claude Code

Push-to-talk diktování pro Windows: držení klávesy → nahrávání → přepis přes Azure → volitelná LLM korekce → vložení textu do aktivního okna. Přepis původní Python verze Tala (faster-whisper + Azure OpenAI) do .NET, pouze pro Windows. Původní Python verze je v historii tohoto repozitáře (poslední commit před přepisem `9662928`) a slouží jen jako reference.

Architektura, nastavení a známá omezení jsou v `README.md`. Tento soubor popisuje rozhodnutí a stav.

## Rozhodnutí (neměnit bez důvodu)

- **.NET 10 + WPF**, ne WinUI 3 (průhledné click-through okno, které nekrade fokus) ani Python UI (bylo pomalé).
- **Tala.Core je bez UI a bez Windows závislostí.** Pipeline jde testovat bez oken. Win32 věci (hook, SendInput, schránka, NAudio) patří do `Tala.App`.
- **Přepis jen přes Azure Speech** (streaming, za rozhraním `ISpeechToText` kvůli testům). Dávkový přepis přes Azure OpenAI (`gpt-transcribe`, `gpt-4o-mini-transcribe`) byl odstraněn 2026-12-18: po puštění klávesy 0,6 až 1,1 s místo 0,3 s a bez lexikální podoby.
- **Azure OpenAI se volá přes HttpClient**, ne přes SDK, aby byl request vidět a nezávisel na verzi SDK. Chat přes v1 API (`/openai/v1/chat/completions`). Pozor: v1 `/audio/transcriptions` vracel na AIServices resource `DeploymentNotFound`, fungovala jen cesta `/openai/deployments/{name}/audio/transcriptions?api-version=2025-04-01-preview`.
- **Jeden resource Azure AI Foundry (AIServices)** pro Azure OpenAI i Azure Speech: Speech jde přes klíč z Foundry + region v `SpeechConfig.FromSubscription`, samostatný Speech resource není potřeba. Deploymenty typu GlobalStandard jsou levnější, ale inference může proběhnout mimo region. Azure Speech zpracovává v regionu.
- **Korekce (GPT-6 Luna) je nadstavba:** když selže, vloží se surový přepis. Pod `Correction.MinWords` slov se korekce přeskakuje.
- **Overlay nikdy nesmí získat fokus** (WS_EX_NOACTIVATE). Jinak se text vloží do špatného okna. Není click-through (bez WS_EX_TRANSPARENT), aby šel přetáhnout myší. Přetahuje se ručně přes SetWindowPos, ne `DragMove` (systémová smyčka přesunu by ho mohla aktivovat). Pozice ve fyzických pixelech v `Overlay.X/Y`, ukládá ji `SettingsStore.SaveOverlayPosition`, která mění jen tuto část souboru.
- **Push-to-talk je Ctrl+Alt** jako v Python verzi (`Hotkey.Keys`, logika v `Tala.Core/Input/HotkeyChord`, testovaná bez Windows). Falešný LCtrl z AltGr (scan code 0x21D) se ignoruje, jinak by psaní `@` spouštělo nahrávání. Jiná klávesa během držení nahrávání ukončí (Ctrl+Alt+T zůstane zkratkou).
- **Callback hooku musí být rychlý.** Jen zařadí práci do fronty Dispatcheru. Stisk i puštění jdou přes stejnou frontu, aby se zachovalo pořadí.
- **V aplikaci se edituje jen část nastavení** (`Tala.Core/Settings/EditableSettings`): endpoint, API klíč (jeden pro Speech i OpenAI), region, odborné termíny (`AzureSpeech.PhraseList`) a zkratka. Termíny dostává i korekce (`DefaultPrompts.WithTerms`, připojí se k promptu, ověřeno benchmarkem bez přepisování jiných slov). Ukládá se patchem jen těchto hodnot, pak se aplikace restartuje (`--restart`, nová instance počká na mutex). Zbytek jen v `settings.json`. Neúplné nastavení aplikaci neukončí, otevře se Nastavení s vysvětlením.
- **Výchozí hodnoty v kódu nesmí obsahovat nic specifického pro uživatele** (termíny, endpoint). Seznam termínů je ve výchozím stavu prázdný.
- **`settings.json` obsahuje jen hodnoty odlišné od výchozích.** Nikdy se nezapisuje celé nastavení, jen patch (`SettingsStore.Patch`), aby se změny výchozích hodnot v kódu projevily.
- **Náklady jsou odhad z ceníku v `Pricing`**: přepis podle `audio_ms` všech diktátů (i prázdných a chybných), korekce podle tokenů z `usage` odpovědi (`correction_input_tokens`, `correction_output_tokens`). Záznamy z doby před ukládáním tokenů (do 2026-12-18) se odhadují konstantami v `CostEstimate`. Krátká ťuknutí pod `MinRecordingMs` se neukládají, i když zvuk do Speech odešel.
- **Přepsaný text se ve výchozím stavu neukládá** (`Stats.StoreText = false`).

## Stav

- `dotnet build Tala.slnx` projde bez chyb i varování (včetně WPF projektu `Tala.App`), `dotnet test` projde 47/47 (ověřeno 2026-12-18 na .NET SDK 10.0.204).
- Celý průchod (Azure Speech `cs-CZ` → korekce `gpt-6-luna` → vložení) ověřen ručně 2026-12-18: přepis po puštění ~0,3 s, korekce 1,2 až 1,5 s u 20 až 90 slov, ta tvoří většinu latence. Vkládání ověřeno v Teams, Outlooku, VS Code a terminálu, overlay nad fullscreen aplikacemi neověřen.
- Porovnání korekce 2026-12-18 (`tools/Tala.Bench`, 3 přepisy, 9 až 85 slov): Luna je u krátkých textů o 0,2 až 0,3 s pomalejší než `gpt-4o-mini`, u 85 slov rychlejší (1,7 až 1,9 s proti 2,2 až 2,3 s). `gpt-4o-mini` změnil „GPT-4o mini“ na „GPT-4“. Zůstáváme u Luny (levnější, kvalitnější).
- Korekce dostává lexikální podobu ze Speech (`OutputFormat.Detailed`, `NBest[0].Lexical`), ne Display. Display převádí číslovky na číslice a ztrácí tvar („za druhé“ → „za 2“, „v prvním a v druhém“ → „v 1 AV 2“), což z promptu nejde vrátit. Display se vkládá, jen když se korekce přeskočí nebo selže. Lexikální text se ukládá do `lexical_text`.
- Prompt korekce (2026-12-18): cílem je běžný diktovaný text, ne obchodní ani finanční data. Data, časy, letopočty, částky a procenta číslicemi, ostatní číslovky slovy. Zachovávat všechna slova včetně hovorových („já“, „to znamená“, „a tak podobně“), mazat jen neslovní zvuky a zadrhnutí. Předchozí prompt („odstraň výplňová slova, pokud nenesou význam“) vedl k přeformulování vět.
- Interpunkci určuje Luna z lexikálního textu, Display jako nápovědu záměrně neposíláme: Speech dělí věty podle pauz a rozděluje i souvislou větu, kde mluvčí jen zaváhal. Luna to podle smyslu má správně.
- Výstupy korekce nejsou deterministické (u 85 slov jiný výsledek v každém běhu). Nevyzkoušeno, zda Luna přijímá `temperature`/`seed`.
- Instalace a aktualizace: `scripts/Install-Tala.ps1` do `%LocalAppData%\Programs\Tala` s autostartem přes HKCU Run (ověřeno 2026-12-18 i jako aktualizace běžící instance). Běžící nainstalovaná Tala drží jedinou instanci, takže před `dotnet run` ji ukonči.
- Klíče v `settings.json` jsou šifrované přes DPAPI (CurrentUser, předpona `dpapi:`). Nastavení se vyplňuje v aplikaci, klíč vložený do souboru ručně jako prostý text aplikace při startu sama zašifruje. Šifrování je ve `Tala.App/Interop/DpapiSecretProtector.cs` (sdílené s `Tala.Bench`, proto je Bench `net10.0-windows`), `Tala.Core` zná jen `ISecretProtector`. Entra ID zamítnuto: vyžadovalo by `az login` a role na každém stroji.
- GPT-6 Luna odmítá `reasoning_effort: "minimal"`, používá se `none`.

## Další kroky

Žádné nejsou naplánované.

Zamítnuto 2026-12-18: Realtime API (streamovaný přepis přes gpt-transcribe) a A/B porovnání poskytovatelů. Přepis po puštění trvá v mediánu 0,3 s z celkových 1,8 s, většinu tvoří korekce, rychlost je dostatečná.

## Konvence

- Komentáře a texty v UI česky, identifikátory anglicky.
- Bez pomlček typu em dash v textech.
- Nové chování pipeline pokrýt testem v `tests/Tala.Core.Tests` (fake implementace jsou v `Fakes.cs`).
- Nastavení se čte jen při startu z `%AppData%\Tala\settings.json`.
