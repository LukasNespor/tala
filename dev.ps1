# Quick dev helpers — run from the repo root
# Usage:
#   .\dev.ps1 setup      — create .venv and install runtime dependencies
#   .\dev.ps1 setup-dev  — install dev dependencies (pyinstaller, pytest) on top
#   .\dev.ps1 run        — activate venv and start the app
#   .\dev.ps1 test       — run the pytest suite
#   .\dev.ps1 build      — build a single-file exe with PyInstaller
#   .\dev.ps1 shell      — activate venv and open an interactive shell

param([string]$Command = "shell")

$venv = "$PSScriptRoot\.venv\Scripts"

switch ($Command) {
    "setup" {
        python -m venv "$PSScriptRoot\.venv"
        & "$venv\pip.exe" install -r "$PSScriptRoot\requirements.txt"
    }
    "setup-dev" {
        & "$venv\pip.exe" install -r "$PSScriptRoot\requirements-dev.txt"
    }
    "run" {
        & "$venv\python.exe" "$PSScriptRoot\src\main.py"
    }
    "test" {
        & "$venv\python.exe" -m pytest
    }
    "build" {
        & "$venv\pyinstaller.exe" `
            --onefile `
            --windowed `
            --name tala `
            --paths "$PSScriptRoot\src" `
            "$PSScriptRoot\src\main.py"
    }
    "shell" {
        & "$venv\Activate.ps1"
    }
    default {
        Write-Error "Unknown command '$Command'. Use: setup | setup-dev | run | test | build | shell"
    }
}
