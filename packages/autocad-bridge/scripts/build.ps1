param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$AcadDir = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$SlnPath = Join-Path $RepoRoot "CADPilot.sln"

$MsBuildCandidates = @(
    "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe",
    "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
)

$MsBuildExe = $MsBuildCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $MsBuildExe) {
    throw "MSBuild.exe not found on this Windows system."
}

$BuildArgs = @(
    $SlnPath,
    "/p:Configuration=$Configuration",
    "/p:Platform=x64",
    "/v:minimal"
)
if ($AcadDir -ne "") {
    $BuildArgs += "/p:AcadSdkDir=$AcadDir"
}

Write-Host "[BUILD] Using compiler: $MsBuildExe"
& $MsBuildExe @BuildArgs
if ($LASTEXITCODE -ne 0) {
    throw "MSBuild failed with exit code $LASTEXITCODE"
}

$OutDir = Join-Path $RepoRoot "build\$Configuration"
$BundleWin64 = Join-Path $RepoRoot "bundle\CADPilot.bundle\Contents\Win64"
New-Item -ItemType Directory -Force -Path $BundleWin64 | Out-Null

Copy-Item -Force (Join-Path $OutDir "CadPilot.Core.dll") $BundleWin64
Copy-Item -Force (Join-Path $OutDir "CadPilot.UI.dll") $BundleWin64
if (Test-Path (Join-Path $OutDir "CadPilot.Standalone.exe")) {
    Copy-Item -Force (Join-Path $OutDir "CadPilot.Standalone.exe") $BundleWin64
}

Write-Host "[BUILD] Packaged bundle binaries into: $BundleWin64"
