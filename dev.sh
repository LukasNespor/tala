#!/bin/bash
# Quick dev helpers — run from the repo root
# Usage:
#   ./dev.sh setup    — create .venv and install dependencies
#   ./dev.sh run      — activate venv and start the app
#   ./dev.sh build    — build a .app bundle with PyInstaller
#   ./dev.sh shell    — open a shell with the venv activated

set -e

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
VENV="$SCRIPT_DIR/.venv/bin"

case "${1:-shell}" in
  setup)
    python3 -m venv "$SCRIPT_DIR/.venv"
    "$VENV/pip" install -r "$SCRIPT_DIR/requirements.txt"
    ;;
  run)
    "$VENV/python" "$SCRIPT_DIR/src/main.py"
    ;;
  build)
    "$VENV/pyinstaller" \
      --onefile \
      --windowed \
      --name tala \
      --paths "$SCRIPT_DIR/src" \
      "$SCRIPT_DIR/src/main.py"
    ;;
  shell)
    source "$VENV/activate" && exec "$SHELL"
    ;;
  *)
    echo "Unknown command '$1'. Use: setup | run | build | shell" >&2
    exit 1
    ;;
esac
