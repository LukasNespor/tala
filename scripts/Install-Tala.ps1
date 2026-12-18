<#
.SYNOPSIS
Builds Tala, installs it into the user profile and sets it to start at sign-in.

.DESCRIPTION
- dotnet publish (Release) into a temporary folder, then a copy to %LocalAppData%\Programs\Tala.
- Start menu shortcut.
- Start at sign-in through HKCU\Software\Microsoft\Windows\CurrentVersion\Run (value "Tala").
  It can also be turned off in Task Manager on the Startup apps page.
- A running Tala is stopped before copying, and the installed version is started afterwards.

Neither install nor uninstall changes the settings and statistics in %AppData%\Tala.
No administrator rights needed. Run it in a regular terminal, not in a sandbox.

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
    # Also stops a development instance (dotnet run): the single-instance lock would keep the new version from starting.
    $running = Get-Process -Name "Tala" -ErrorAction SilentlyContinue
    foreach ($p in $running) {
        Write-Host "Stopping running Tala (PID $($p.Id), $($p.Path))"
        Stop-Process -Id $p.Id -Force
        $p.WaitForExit(5000) | Out-Null
    }
}

if ($Uninstall) {
    Stop-Tala
    Remove-ItemProperty -Path $runKey -Name "Tala" -ErrorAction SilentlyContinue
    if (Test-Path $shortcut) { Remove-Item $shortcut -Force }
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    Write-Host "Tala uninstalled. Settings and statistics remain in $(Join-Path $env:APPDATA "Tala")."
    return
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET SDK is missing (dotnet command). Install the .NET 10 SDK."
}

# Publish into a temporary folder so a failed build does not damage the installed version.
$staging = Join-Path ([IO.Path]::GetTempPath()) "tala-publish-$([Guid]::NewGuid().ToString("N"))"
try {
    Write-Host "Sestavuji (Release)..."
    dotnet publish $project -c Release -o $staging --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish exited with code $LASTEXITCODE." }
    if (-not (Test-Path (Join-Path $staging "Tala.exe"))) { throw "Tala.exe is missing in the build output." }

    Stop-Tala

    # Clean copy so no libraries from an older version remain in the folder.
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    Copy-Item -Path (Join-Path $staging "*") -Destination $InstallDir -Recurse -Force
    Write-Host "Installed to $InstallDir"
}
finally {
    if (Test-Path $staging) { Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue }
}

$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($shortcut)
$lnk.TargetPath = $exe
$lnk.WorkingDirectory = $InstallDir
$lnk.IconLocation = "$exe,0"
$lnk.Description = "Tala, dictation"
$lnk.Save()
Write-Host "Start menu shortcut: $shortcut"

if ($NoAutostart) {
    Remove-ItemProperty -Path $runKey -Name "Tala" -ErrorAction SilentlyContinue
    Write-Host "Start at sign-in turned off."
}
else {
    Set-ItemProperty -Path $runKey -Name "Tala" -Value "`"$exe`""
    Write-Host "Start at sign-in turned on."
}

if (-not $NoStart) {
    Start-Process -FilePath $exe -WorkingDirectory $InstallDir
    Write-Host "Tala started."
}
