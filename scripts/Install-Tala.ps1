<#
.SYNOPSIS
Sestaví Talu, nainstaluje ji do profilu uživatele a nastaví spouštění po přihlášení.

.DESCRIPTION
- dotnet publish (Release) do dočasné složky, pak kopie do %LocalAppData%\Programs\Tala.
- Zástupce v nabídce Start.
- Spouštění po přihlášení přes HKCU\Software\Microsoft\Windows\CurrentVersion\Run (hodnota "Tala").
  Jde vypnout i ve Správci úloh na kartě Aplikace po spuštění.
- Běžící Tala se před kopírováním ukončí a po instalaci se spustí nainstalovaná verze.

Nastavení a statistiky v %AppData%\Tala instalace ani odinstalace nemění.
Nepotřebuje práva správce. Spouštět v běžném terminálu, ne v sandboxu.

.EXAMPLE
.\scripts\Install-Tala.ps1
.\scripts\Install-Tala.ps1 -NoAutostart
.\scripts\Install-Tala.ps1 -Uninstall
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\Tala"),
    [switch]$NoAutostart,
    [switch]$NoStart,
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repoRoot "src\Tala.App\Tala.App.csproj"
$exe = Join-Path $InstallDir "Tala.exe"
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$shortcut = Join-Path ([Environment]::GetFolderPath("Programs")) "Tala.lnk"

function Stop-Tala {
    # Ukončí i vývojovou instanci (dotnet run): kvůli jedné instanci by se nová verze nespustila.
    $running = Get-Process -Name "Tala" -ErrorAction SilentlyContinue
    foreach ($p in $running) {
        Write-Host "Ukončuji běžící Talu (PID $($p.Id), $($p.Path))"
        Stop-Process -Id $p.Id -Force
        $p.WaitForExit(5000) | Out-Null
    }
}

if ($Uninstall) {
    Stop-Tala
    Remove-ItemProperty -Path $runKey -Name "Tala" -ErrorAction SilentlyContinue
    if (Test-Path $shortcut) { Remove-Item $shortcut -Force }
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    Write-Host "Tala odinstalována. Nastavení a statistiky zůstaly v $(Join-Path $env:APPDATA "Tala")."
    return
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "Chybí .NET SDK (příkaz dotnet). Nainstaluj .NET 10 SDK."
}

# Publish do dočasné složky, aby nepovedený build nepoškodil nainstalovanou verzi.
$staging = Join-Path ([IO.Path]::GetTempPath()) "tala-publish-$([Guid]::NewGuid().ToString("N"))"
try {
    Write-Host "Sestavuji (Release)..."
    dotnet publish $project -c Release -o $staging --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish skončil s kódem $LASTEXITCODE." }
    if (-not (Test-Path (Join-Path $staging "Tala.exe"))) { throw "Ve výstupu buildu chybí Tala.exe." }

    Stop-Tala

    # Čistá kopie, ať ve složce nezůstanou knihovny ze starší verze.
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    Copy-Item -Path (Join-Path $staging "*") -Destination $InstallDir -Recurse -Force
    Write-Host "Nainstalováno do $InstallDir"
}
finally {
    if (Test-Path $staging) { Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue }
}

$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($shortcut)
$lnk.TargetPath = $exe
$lnk.WorkingDirectory = $InstallDir
$lnk.IconLocation = "$exe,0"
$lnk.Description = "Tala, diktování"
$lnk.Save()
Write-Host "Zástupce v nabídce Start: $shortcut"

if ($NoAutostart) {
    Remove-ItemProperty -Path $runKey -Name "Tala" -ErrorAction SilentlyContinue
    Write-Host "Spouštění po přihlášení vypnuto."
}
else {
    Set-ItemProperty -Path $runKey -Name "Tala" -Value "`"$exe`""
    Write-Host "Spouštění po přihlášení zapnuto."
}

if (-not $NoStart) {
    Start-Process -FilePath $exe -WorkingDirectory $InstallDir
    Write-Host "Tala spuštěna."
}
