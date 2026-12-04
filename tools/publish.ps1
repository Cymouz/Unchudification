<#
.SYNOPSIS
    Builds a release of Unchudification: runs the tests, publishes a Release build for 64-bit
    Windows, and puts two downloads in artifacts\:
      Unchudification-Setup-<version>.exe     the installer most people want
      Unchudification-<version>-portable.zip  the same app, run straight from a folder

.EXAMPLE
    .\tools\publish.ps1
    Includes the .NET runtime, so nothing else needs installing.

.EXAMPLE
    .\tools\publish.ps1 -FrameworkDependent -SkipInstaller
    Smaller zip only; users need the .NET 10 Desktop Runtime.
#>
param(
    [switch]$FrameworkDependent,
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'Unchudification\Unchudification.csproj'
[xml]$projectXml = Get-Content $project
$version = ($projectXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'Set <Version> in Unchudification.csproj first.' }

$selfContained = -not $FrameworkDependent
$flavor = if ($selfContained) { 'portable' } else { 'portable-needs-dotnet' }
$artifacts = Join-Path $root 'artifacts'
$output = Join-Path $artifacts "Unchudification-$version"
$zip = Join-Path $artifacts "Unchudification-$version-$flavor.zip"

# Find the Inno Setup compiler before spending minutes on the build.
$iscc = $null
if (-not $SkipInstaller) {
    $iscc = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) {
        throw 'Inno Setup 6 is needed for Setup.exe: winget install JRSoftware.InnoSetup (or pass -SkipInstaller).'
    }
}

if (-not $SkipTests) {
    Write-Host 'Running tests...'
    dotnet run --project (Join-Path $root 'Unchudification.RecognitionTests') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed; nothing was packaged.' }
}

if (Test-Path $output) { Remove-Item $output -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

Write-Host "Publishing Unchudification $version ($flavor)..."
dotnet publish $project -c Release -r win-x64 --self-contained:$selfContained `
    -p:DebugType=None -p:DebugSymbols=false -o $output
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
# Import libraries for native linking are not needed at run time.
Get-ChildItem $output -Filter *.lib | Remove-Item -Force
# GPL: the licence text travels with every copy.
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $output 'LICENSE.txt')

if ($iscc) {
    Write-Host 'Building Setup.exe...'
    & $iscc /Q "/DAppVersion=$version" "/DSourceDir=$output" "/DOutputDir=$artifacts" `
        (Join-Path $PSScriptRoot 'installer\Unchudification.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }
}

# The zip gets a short readme; the installer doesn't need one.
$runtimeNote = if ($selfContained) {
    'Everything it needs is included; nothing else needs installing.'
} else {
    'Requires the .NET 10 Desktop Runtime (x64): https://dotnet.microsoft.com/download/dotnet/10.0'
}
$readme = Join-Path $output 'README.txt'
@"
Unchudification $version (portable)

Unzip anywhere and run Unchudification.exe. Nothing is installed; delete the folder to remove it.
Prefer an installer with a Start menu shortcut? Get Unchudification-Setup-$version.exe instead.

$runtimeNote
Windows 10 version 2004 (build 19041) or later, 64-bit.

Settings and game setups are stored in %LOCALAPPDATA%\Unchudification.
The webcam is only used during a push-up challenge or calibration; video never leaves this computer.
Press Esc or the Skip button to leave a challenge at any time.
"@ | Set-Content $readme -Encoding utf8
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip
Remove-Item $readme

Write-Host ''
Get-ChildItem $artifacts -File | Where-Object { $_.Name -like "Unchudification*$version*" } | ForEach-Object {
    Write-Host ("  {0}  ({1} MB)" -f $_.FullName, [math]::Round($_.Length / 1MB, 1))
}
