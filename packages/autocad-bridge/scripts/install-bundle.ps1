$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$BuildScript = Join-Path $PSScriptRoot "build.ps1"

if (-not (Test-Path (Join-Path $RepoRoot "bundle\CADPilot.bundle\Contents\Win64\CadPilot.Core.dll"))) {
    & $BuildScript -Configuration Release
}

$SourceBundle = Join-Path $RepoRoot "bundle\CADPilot.bundle"
$TargetRoot = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins"
$TargetBundle = Join-Path $TargetRoot "CADPilot.bundle"
$TargetWin64 = Join-Path $TargetBundle "Contents\Win64"

New-Item -ItemType Directory -Force -Path $TargetWin64 | Out-Null

# 清理此前残留的历史临时旧版本文件（未锁定则立即清除）
Get-ChildItem -LiteralPath $TargetWin64 -Filter "*.old_*" -ErrorAction SilentlyContinue | ForEach-Object {
    try { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue } catch { }
}

Copy-Item -LiteralPath (Join-Path $SourceBundle "PackageContents.xml") -Destination (Join-Path $TargetBundle "PackageContents.xml") -Force

$SourceWin64 = Join-Path $SourceBundle "Contents\Win64"
$LockedDuringHotSwap = $false
Get-ChildItem -LiteralPath $SourceWin64 -File | ForEach-Object {
    $srcFile = $_.FullName
    $dstFile = Join-Path $TargetWin64 $_.Name
    try {
        Copy-Item -LiteralPath $srcFile -Destination $dstFile -Force
    }
    catch {
        if (Test-Path -LiteralPath $dstFile) {
            $bakName = $_.Name + ".old_" + [DateTime]::Now.Ticks
            Rename-Item -LiteralPath $dstFile -NewName $bakName -Force
            Copy-Item -LiteralPath $srcFile -Destination $dstFile -Force
            $LockedDuringHotSwap = $true
        }
        else {
            throw
        }
    }
}

Write-Host "[INSTALL] Deployed CADPilot.bundle to: $TargetBundle"
if ($LockedDuringHotSwap) {
    Write-Host "[INSTALL] Note: An open AutoCAD instance was using previous binaries; hot-swapped cleanly and v2.0.0 will load on next AutoCAD launch."
}
Write-Host "[INSTALL] Launch AutoCAD and run CPSTUDIO to open the dockable workbench."
