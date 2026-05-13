# Tala

Global hotkey dictation app for Windows and macOS. Hold **Ctrl+Alt**, speak, release. Audio is transcribed locally with [faster-whisper](https://github.com/SYSTRAN/faster-whisper) (or MLX Whisper on Apple Silicon), cleaned up by Azure OpenAI GPT-4o-mini, copied to clipboard, and saved locally.

> **Note:** The macOS / Apple Silicon (MLX) path has not been tested yet. Code is in place but unverified on real hardware — expect to debug.

## Requirements

- Python 3.10+
- Azure OpenAI resource with a GPT-4o-mini deployment (for cleanup)
- Windows or macOS

## Setup

```powershell
# Windows
.\dev.ps1 setup
```

```bash
# macOS
./dev.sh setup
```

Copy `.env.example` to `.env` and fill in your Azure credentials:

```bash
cp .env.example .env
```

| Variable | Description |
|---|---|
| `AZURE_OPENAI_ENDPOINT` | Your Azure OpenAI endpoint URL |
| `AZURE_OPENAI_API_KEY` | Your Azure OpenAI API key |
| `CLEANUP_DEPLOYMENT` | GPT-4o-mini deployment name (default: `gpt-4o-mini`) |
| `API_VERSION` | Azure OpenAI API version (default: `2024-06-01`) |
| `WHISPER_MODEL` | faster-whisper model name (default: `distil-large-v3`) |

## Run

```bash
python src/main.py
```

Or use the dev helpers:

```powershell
# Windows
.\dev.ps1 run
```

```bash
# macOS
./dev.sh run
```

## Usage

1. The app window shows your dictation history.
2. Hold **Ctrl+Alt** and speak.
3. Release to stop — the app transcribes locally, cleans up with GPT-4o-mini, and copies the result to clipboard.
4. Paste anywhere with **Ctrl+V**.
5. All dictations are saved in `dictations.db` and visible in the app, with per-entry timing stats and a Delete button.

## Build a standalone executable

```powershell
# Windows — produces dist/tala.exe
.\dev.ps1 build
```

```bash
# macOS — produces dist/tala
./dev.sh build
```

## Notes

- Transcription runs entirely offline — audio never leaves your machine.
- On Apple Silicon, `mlx-whisper` is used automatically for faster inference.
- On other platforms, `faster-whisper` runs on CPU with int8 quantization.
- Audio is recorded at 16 kHz mono, optimised for Whisper.
- Temp WAV files are deleted immediately after transcription.
- `dictations.db` is created in the working directory on first run.
