<#
.SYNOPSIS
    Publishes the SkyCam apps into one folder and zips it, ready to copy to the target PC.

.DESCRIPTION
    Every app is published self-contained for Windows into the same bin folder, so the target PC needs no .NET
    install and the launcher finds the other apps next to itself. The result is:

        artifacts\SkyCam-<version>-<runtime>\
            Start SkyCam.cmd     opens the launcher
            README.txt           how to install and run
            scenarios\           simulator scenarios (the Simulator finds this folder above bin)
            bin\                 all the exes and everything they need
        artifacts\SkyCam-<version>-<runtime>.zip

    To add an app to the deployment, add its project name to $Apps below.

.PARAMETER Runtime
    The target PC's Windows runtime: win-x64 (default, almost every PC) or win-arm64.

.PARAMETER Configuration
    Release (default) or Debug.

.PARAMETER OutputRoot
    Where the folder and zip go. Default: artifacts at the repository root.

.PARAMETER SkipTests
    Don't run the tests first.

.EXAMPLE
    .\deploy\publish.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$OutputRoot,

    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

# The apps that go on the target PC, by project name (src\<name>\<name>.csproj).
$Apps = @(
    'SkyCam.Launcher'
    'SkyCam.App'
    'SkyCam.Viewer'
    'SkyCam.Simulator'
    'SkyCam.Recorder'
    'SkyCam.Simulation.Cli'
    'SkyCam.Tools.CameraProbe'
)

$repo = Split-Path -Parent $PSScriptRoot
if (-not $OutputRoot) { $OutputRoot = Join-Path $repo 'artifacts' }

function Invoke-Checked {
    param([string]$What, [scriptblock]$Command)
    Write-Host "==> $What" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit code $LASTEXITCODE)." }
}

# Version from Directory.Build.props, plus the commit, so the zip says what it holds.
[xml]$props = Get-Content (Join-Path $repo 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { $version = '0.0.0' }
$commit = (& git -C $repo rev-parse --short HEAD 2>$null)
$branch = (& git -C $repo rev-parse --abbrev-ref HEAD 2>$null)
$dirty = (& git -C $repo status --porcelain 2>$null)

$name = "SkyCam-$version-$Runtime"
$stage = Join-Path $OutputRoot $name
$bin = Join-Path $stage 'bin'
$zip = Join-Path $OutputRoot "$name.zip"

if (-not $SkipTests) {
    Invoke-Checked 'Running tests' { dotnet test (Join-Path $repo 'SkyCam.slnx') -c $Configuration --nologo }
}

if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
if (Test-Path $zip) { Remove-Item -Force $zip }
New-Item -ItemType Directory -Force $bin | Out-Null

foreach ($app in $Apps) {
    $project = Join-Path $repo "src\$app\$app.csproj"
    if (-not (Test-Path $project)) { throw "Can't find $project. Is it still in `$Apps by its right name?" }
    Invoke-Checked "Publishing $app" {
        dotnet publish $project -c $Configuration -r $Runtime --self-contained true -o $bin --nologo `
            -p:DebugType=none -p:GenerateDocumentationFile=false
    }
}

Copy-Item -Recurse (Join-Path $repo 'scenarios') (Join-Path $stage 'scenarios')

# A double-click way in, so nobody has to find the launcher among the files in bin.
Set-Content -Encoding ascii (Join-Path $stage 'Start SkyCam.cmd') @'
@echo off
start "" "%~dp0bin\SkyCam.Launcher.exe"
'@

$built = Get-Date -Format 'yyyy-MM-dd HH:mm'
$state = if ($dirty) { ' (with uncommitted changes)' } else { '' }
$exeList = ($Apps | ForEach-Object { "    bin\$_.exe" }) -join "`r`n"
$exeList = $exeList -replace 'SkyCam\.Simulation\.Cli\.exe', 'skycam-sim.exe'
Set-Content -Encoding utf8 (Join-Path $stage 'README.txt') @"
SkyCam $version for $Runtime
Built $built from $branch at $commit$state.

Install
  1. Copy this zip to the target PC and unzip it anywhere, e.g. D:\SkyCam.
     (To update, delete or rename the old folder first, then unzip the new one in its place.)
  2. Double-click "Start SkyCam.cmd" to open the launcher. Nothing else to install:
     .NET is included in the bin folder.

If Windows says the files came from another computer and blocks them, right-click the zip,
choose Properties, tick Unblock, then unzip again.

The programs, all in bin:
$exeList

Settings, logs and recordings are not in this folder, so replacing it keeps them:
  settings and logs  %LOCALAPPDATA%\SkyCam
  recordings         %USERPROFILE%\SkyCam\recordings (change it in the apps)
"@

Write-Host "==> Zipping $zip" -ForegroundColor Cyan
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal

$sizeMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host ""
Write-Host "Done: $zip ($sizeMb MB)" -ForegroundColor Green
Write-Host "Copy it to the target PC, unzip, and run 'Start SkyCam.cmd'."
