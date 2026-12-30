# Installs TrayVault for the current user (no admin rights needed).
$ErrorActionPreference = 'Stop'
$source  = Join-Path $PSScriptRoot 'publish\TrayVault.exe'
$target  = Join-Path $env:LOCALAPPDATA 'Programs\TrayVault'
$exe     = Join-Path $target 'TrayVault.exe'

if (-not (Test-Path $source)) { throw "Build output not found: $source" }

# Stop a running copy so the exe can be replaced
$running = Get-Process TrayVault -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}

New-Item -ItemType Directory -Force $target | Out-Null
for ($i = 1; ; $i++) {
    try { Copy-Item $source $exe -Force; break }
    catch { if ($i -ge 10) { throw }; Start-Sleep -Milliseconds 500 }
}

# Start Menu shortcut
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'TrayVault.lnk'))
$lnk.TargetPath = $exe
$lnk.WorkingDirectory = $target
$lnk.Description = 'TrayVault - local encrypted password tray'
$lnk.Save()

# Start with Windows (can be turned off from the tray menu)
New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TrayVault' -Value "`"$exe`"" -PropertyType String -Force | Out-Null

Start-Process $exe
Write-Host "TrayVault installed to $exe and started. Look for the blue lock icon in the tray (or press Ctrl+Alt+P)." -ForegroundColor Green
