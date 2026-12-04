<#
.SYNOPSIS
    Removes Unchudification for the current user. Started from Settings > Apps.

.DESCRIPTION
    Closes the app, removes the Start with Windows entry (if it points at this copy), the
    Start menu shortcut, the Settings > Apps entry, and the program folder.
    Settings, game profiles and logs in %LOCALAPPDATA%\Unchudification are kept unless you
    say otherwise (or pass -RemoveUserData), so a reinstall picks up where you left off.
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Unchudification'),
    [string]$ShortcutDir = (Join-Path ([Environment]::GetFolderPath('Programs')) ''),
    [string]$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Unchudification',
    [string]$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
    [string]$UserDataDir = (Join-Path $env:LOCALAPPDATA 'Unchudification'),
    [switch]$RemoveUserData,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$InstallDir = [IO.Path]::GetFullPath($InstallDir)

# Safety: only ever delete a folder that really is an Unchudification install.
if (-not (Test-Path (Join-Path $InstallDir 'Unchudification.exe'))) {
    Write-Warning "No Unchudification install found in $InstallDir; removing only the shortcut and registry entries."
    $deleteFolder = $false
} else {
    $deleteFolder = $true
}

Get-Process -Name 'Unchudification' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { $_ | Stop-Process -Force; $_ | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue }

# The app's own "Start with Windows" value; left alone if it belongs to another copy.
$startup = (Get-ItemProperty -Path $RunKey -Name 'Unchudification' -ErrorAction SilentlyContinue).Unchudification
if ($startup -and $startup.IndexOf($InstallDir, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
    Remove-ItemProperty -Path $RunKey -Name 'Unchudification'
}

Remove-Item -LiteralPath (Join-Path $ShortcutDir 'Unchudification.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item -Path $UninstallKey -Recurse -Force -ErrorAction SilentlyContinue

if ($deleteFolder) {
    # This script lives in the folder being deleted; PowerShell has already read it.
    Set-Location ([IO.Path]::GetTempPath())
    Remove-Item -LiteralPath $InstallDir -Recurse -Force
}

$removeData = $RemoveUserData.IsPresent
if (-not $Quiet -and -not $removeData -and (Test-Path $UserDataDir)) {
    $answer = Read-Host "Also delete your settings, game profiles and logs in $UserDataDir? [y/N]"
    $removeData = $answer.Trim().ToLowerInvariant().StartsWith('y')
}
if ($removeData -and (Test-Path $UserDataDir)) {
    Remove-Item -LiteralPath $UserDataDir -Recurse -Force
}

Write-Host 'Unchudification was removed.'
if (-not $Quiet) { Start-Sleep -Seconds 2 }
