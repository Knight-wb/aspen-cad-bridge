$ErrorActionPreference = "Stop"
$TargetBundle = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins\CADPilot.bundle"

if (Test-Path $TargetBundle) {
    Remove-Item -Recurse -Force $TargetBundle
    Write-Host "[UNINSTALL] Removed: $TargetBundle"
} else {
    Write-Host "[UNINSTALL] Bundle not currently installed at: $TargetBundle"
}

$TempRuntime = Join-Path ([System.IO.Path]::GetTempPath()) "cadpilot_runtime"
if (Test-Path $TempRuntime) {
    Remove-Item -Recurse -Force $TempRuntime
}
