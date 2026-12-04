<#
.SYNOPSIS
    Builds a release package of Unchudification: runs the tests, publishes a Release build
    for 64-bit Windows, and zips it into artifacts\.

.EXAMPLE
    .\tools\publish.ps1
    Framework-dependent package (~50 MB). Users need the .NET 10 Desktop Runtime.

.EXAMPLE
    .\tools\publish.ps1 -SelfContained
    Includes the .NET runtime, so nothing else needs installing (larger download).
#>
param(
    [switch]$SelfContained,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'Unchudification\Unchudification.csproj'
[xml]$projectXml = Get-Content $project
$version = ($projectXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'Set <Version> in Unchudification.csproj first.' }

$flavor = if ($SelfContained) { 'win-x64-selfcontained' } else { 'win-x64' }
$name = "Unchudification-$version-$flavor"
$artifacts = Join-Path $root 'artifacts'
$output = Join-Path $artifacts $name
$zip = "$output.zip"

if (-not $SkipTests) {
    Write-Host 'Running tests...'
    dotnet run --project (Join-Path $root 'Unchudification.RecognitionTests') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed; nothing was packaged.' }
}

if (Test-Path $output) { Remove-Item $output -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

Write-Host "Publishing $name..."
dotnet publish $project -c Release -r win-x64 --self-contained:$($SelfContained.IsPresent) `
    -p:DebugType=None -p:DebugSymbols=false -o $output
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
# Import libraries for native linking are not needed at run time.
Get-ChildItem $output -Filter *.lib | Remove-Item -Force
# Per-user installer scripts (plain PowerShell, no installer tooling needed).
Copy-Item (Join-Path $PSScriptRoot 'installer\*') $output
# GPL: the licence text travels with every copy.
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $output 'LICENSE.txt')

$runtimeNote = if ($SelfContained) {
    'This package includes the .NET runtime; nothing else needs installing.'
} else {
    'Requires the .NET 10 Desktop Runtime (x64): https://dotnet.microsoft.com/download/dotnet/10.0'
}
@"
Unchudification $version

To install: double-click Install.cmd. It copies the app to your user folder, adds it to the
Start menu, and lists it in Settings > Apps for uninstalling. No administrator rights needed.
Or just run Unchudification.exe from this folder without installing.

$runtimeNote
Windows 10 version 2004 (build 19041) or later, 64-bit.

Settings and game profiles are stored in %LOCALAPPDATA%\Unchudification.
Put WAV files named like those in Assets\Sounds into %LOCALAPPDATA%\Unchudification\Sounds to replace the sounds.
The webcam is only used during a push-up challenge or calibration; video never leaves this computer.
Press Esc or the Skip button to leave a challenge at any time.
"@ | Set-Content (Join-Path $output 'README.txt') -Encoding utf8

Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip
$sizeMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "Package: $zip ($sizeMb MB)"
