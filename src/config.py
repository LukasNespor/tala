import os
import platform
from dotenv import load_dotenv

# Dev: values are read from .env at the repo root.
# Production exe: fill in the strings below before running PyInstaller.
load_dotenv()

AZURE_OPENAI_ENDPOINT = os.getenv("AZURE_OPENAI_ENDPOINT", "")
AZURE_OPENAI_API_KEY  = os.getenv("AZURE_OPENAI_API_KEY", "")
CLEANUP_DEPLOYMENT    = os.getenv("CLEANUP_DEPLOYMENT", "gpt-4o-mini")
API_VERSION           = os.getenv("API_VERSION", "2024-06-01")

# Model is platform-specific:
#   - Apple Silicon (MLX): full multilingual large-v3-turbo, GPU-accelerated.
#     Value is a HuggingFace repo path consumed directly by mlx-whisper.
#   - Everywhere else (faster-whisper on CPU): distilled English-only medium
#     for speed. Value is a model name resolved by faster-whisper.
_IS_MAC_ARM = platform.system() == "Darwin" and platform.machine() == "arm64"
_DEFAULT_MODEL = "mlx-community/whisper-large-v3-turbo" if _IS_MAC_ARM else "distil-medium.en"
WHISPER_MODEL  = os.getenv("WHISPER_MODEL", _DEFAULT_MODEL)

DB_PATH               = "dictations.db"
SETTINGS_PATH         = "settings.json"
