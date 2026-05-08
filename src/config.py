import os
from dotenv import load_dotenv

# Dev: values are read from .env at the repo root.
# Production exe: fill in the strings below before running PyInstaller.
load_dotenv()

AZURE_OPENAI_ENDPOINT = os.getenv("AZURE_OPENAI_ENDPOINT", "")
AZURE_OPENAI_API_KEY  = os.getenv("AZURE_OPENAI_API_KEY", "")
CLEANUP_DEPLOYMENT    = os.getenv("CLEANUP_DEPLOYMENT", "gpt-4o-mini")
API_VERSION           = os.getenv("API_VERSION", "2024-06-01")
WHISPER_MODEL         = os.getenv("WHISPER_MODEL", "distil-large-v3")
DB_PATH               = "dictations.db"
