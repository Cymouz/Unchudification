<#
.SYNOPSIS
    Installs Unchudification for the current Windows user. No administrator rights needed.

.DESCRIPTION
    Copies the app to %LOCALAPPDATA%\Programs\Unchudification, adds a Start menu shortcut,
    and registers it under Settings > Apps so it can be uninstalled like any other app.
    Nothing is downloaded. Settings and game profiles (in %LOCALAPPDATA%\Unchudification)
    are left alone, so reinstalling or upgrading keeps them.

    Run it through Install.cmd (double-click), or from PowerShell:
        powershell -ExecutionPolicy Bypass -File .\Install.ps1

.PARAMETER Quiet
    No questions; does not start the app afterwards. Used by tests and scripted installs.
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Unchudification'),
    [string]$ShortcutDir = (Join-Path ([Environment]::GetFolderPath('Programs')) ''),
    [string]$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Unchudification',
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$source = $PSScriptRoot
$exeName = 'Unchudification.exe'

function Ask([string]$question, [bool]$default) {
    if ($Quiet) { return $default }
    $hint = if ($default) { '[Y/n]' } else { '[y/N]' }
    $answer = Read-Host "$question $hint"
    if ([string]::IsNullOrWhiteSpace($answer)) { return $default }
    return $answer.Trim().ToLowerInvariant().StartsWith('y')
}

if (-not (Test-Path (Join-Path $source $exeName))) {
    throw "Run this from the unzipped Unchudification folder ($exeName was not found next to it)."
}

$version = (Get-Item (Join-Path $source $exeName)).VersionInfo.ProductVersion
# Framework-dependent builds need the .NET Desktop Runtime; self-contained ones ship it.
$selfContained = Test-Path (Join-Path $source 'coreclr.dll')
if (-not $selfContained) {
    $runtimes = & { try { dotnet --list-runtimes 2>$null } catch { @() } }
    if (-not ($runtimes -match '^Microsoft\.WindowsDesktop\.App 10\.')) {
        Write-Warning 'The .NET 10 Desktop Runtime (x64) is not installed. Unchudification needs it to start.'
        Write-Host  '  Download: https://dotnet.microsoft.com/download/dotnet/10.0  (".NET Desktop Runtime", x64)'
        if (Ask 'Open the download page in your browser?' $false) {
            Start-Process 'https://dotnet.microsoft.com/download/dotnet/10.0'
        }
        if (-not (Ask 'Install anyway (you can add the runtime afterwards)?' $true)) { exit 1 }
    }
}

# An older copy running from the install folder would lock its files.
$running = Get-Process -Name 'Unchudification' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    if (-not (Ask 'Unchudification is running. Close it to continue?' $true)) { exit 1 }
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}

Write-Host "Installing Unchudification $version to $InstallDir ..."
if (Test-Path $InstallDir) {
    # Upgrade: replace the program files only (user data lives elsewhere).
    Get-ChildItem -LiteralPath $InstallDir -Force | Remove-Item -Recurse -Force
} else {
    New-Item -ItemType Directory -Path $InstallDir | Out-Null
}
Get-ChildItem -LiteralPath $source -Force |
    Where-Object { $_.Name -notin @('Install.ps1', 'Install.cmd') } |
    Copy-Item -Destination $InstallDir -Recurse -Force

$exe = Join-Path $InstallDir $exeName
New-Item -ItemType Directory -Path $ShortcutDir -Force | Out-Null
$shortcutPath = Join-Path $ShortcutDir 'Unchudification.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $InstallDir
$shortcut.IconLocation = "$exe,0"
$shortcut.Description = 'Push-up challenges when you die in a game'
$shortcut.Save()
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell)

$uninstaller = Join-Path $InstallDir 'Uninstall.ps1'
$uninstallArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$uninstaller`" -InstallDir `"$InstallDir`" -ShortcutDir `"$ShortcutDir`" -UninstallKey `"$UninstallKey`""
$sizeKb = [int]((Get-ChildItem -LiteralPath $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
New-Item -Path $UninstallKey -Force | Out-Null
$values = @{
    DisplayName     = 'Unchudification'
    DisplayVersion  = "$version"
    Publisher       = 'Unchudification'
    InstallLocation = $InstallDir
    DisplayIcon     = "$exe,0"
    UninstallString = "powershell.exe $uninstallArgs"
    QuietUninstallString = "powershell.exe $uninstallArgs -Quiet"
}
foreach ($entry in $values.GetEnumerator()) {
    New-ItemProperty -Path $UninstallKey -Name $entry.Key -Value $entry.Value -PropertyType String -Force | Out-Null
}
foreach ($flag in 'NoModify', 'NoRepair') {
    New-ItemProperty -Path $UninstallKey -Name $flag -Value 1 -PropertyType DWord -Force | Out-Null
}
New-ItemProperty -Path $UninstallKey -Name 'EstimatedSize' -Value $sizeKb -PropertyType DWord -Force | Out-Null

Write-Host 'Done. Unchudification is in the Start menu, and can be removed from Settings > Apps.'
if (Ask 'Start Unchudification now?' $true) {
    if (-not $Quiet) { Start-Process -FilePath $exe -WorkingDirectory $InstallDir }
}
