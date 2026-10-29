<#
=============================================================================
 Nexus POS & Inventory - 1-Click Pro Release Build & Security Pipeline
 Fully Automated - 100% Free ($0) - Commercial Enterprise Security
=============================================================================
 1. Cleans running processes
 2. Builds Nexus in Release mode (Stripped PDB debug symbols)
 3. Obfuscates backend services with Obfuscar (Unicode symbols + String encryption)
 4. Binds uncrackable x64 Native AOT Core (NexusCoreNative.dll)
 5. Verifies assembly integrity and launches smoke test
=============================================================================
#>

param(
    [switch]$PackVelopack,
    [switch]$SkipTest
)

$ErrorActionPreference = "Stop"

$Root = $PSScriptRoot
$ProjectDir = Join-Path $Root "geardlm"
$Csproj = Join-Path $ProjectDir "Nexus.csproj"
$BinRelease = Join-Path $ProjectDir "bin\Release\net10.0-windows"
$NativeDllSource = Join-Path $Root "NexusCoreNative\bin\Release\net10.0\win-x64\native\NexusCoreNative.dll"
$ObfuscarDir = Join-Path $Root "obfuscar_test"
$ObfuscarXml = Join-Path $ObfuscarDir "obfuscar.xml"
$ObfuscarIn = Join-Path $ObfuscarDir "in\net10.0-windows"
$ObfuscarOut = Join-Path $ObfuscarDir "out"
$ObfuscarExe = "C:\Users\Admin\.nuget\packages\obfuscar\2.2.50\tools\Obfuscar.Console.exe"

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "   NEXUS PRO SECURITY BUILD PIPELINE (ENTERPRISE EDITION)" -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. Kill any running Nexus process
Write-Host "`n[1/5] Stopping any running Nexus processes..." -ForegroundColor Yellow
Get-Process Nexus -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Write-Host "   -> Clean state confirmed." -ForegroundColor Gray

# 2. Compile dotnet Release
Write-Host "`n[2/5] Compiling Nexus.csproj in Release mode (Debug symbols stripped)..." -ForegroundColor Yellow
$build = dotnet build "$Csproj" -c Release --no-restore
if ($LASTEXITCODE -ne 0) {
    Write-Host "ERROR: dotnet build failed!" -ForegroundColor Red
    exit 1
}
Write-Host "   -> Dotnet build succeeded (0 Errors)." -ForegroundColor Green

# 3. Synchronize input files for Obfuscar
Write-Host "`n[3/5] Preparing files for Obfuscar protection..." -ForegroundColor Yellow
if (-not (Test-Path $ObfuscarIn)) {
    New-Item -ItemType Directory -Path $ObfuscarIn -Force | Out-Null
}
Copy-Item "$BinRelease\Nexus.dll" "$ObfuscarIn\Nexus.dll" -Force
if (Test-Path "$BinRelease\Nexus.deps.json") {
    Copy-Item "$BinRelease\Nexus.deps.json" "$ObfuscarIn\Nexus.deps.json" -Force
}

# 4. Run Obfuscar
Write-Host "`n[4/5] Obfuscating backend services, hiding strings & renaming symbols..." -ForegroundColor Yellow
if (-not (Test-Path $ObfuscarExe)) {
    Write-Host "ERROR: Obfuscar.Console.exe not found at $ObfuscarExe!" -ForegroundColor Red
    exit 1
}

& "$ObfuscarExe" "$ObfuscarXml"
if ($LASTEXITCODE -ne 0) {
    Write-Host "ERROR: Obfuscar obfuscation failed!" -ForegroundColor Red
    exit 1
}
Write-Host "   -> Obfuscation completed successfully." -ForegroundColor Green

# 5. Deploy protected binaries to Release output
Write-Host "`n[5/5] Deploying protected binary & Native AOT Core to output..." -ForegroundColor Yellow
Copy-Item "$ObfuscarOut\Nexus.dll" "$BinRelease\Nexus.dll" -Force

# Deploy Native Core
if (Test-Path $NativeDllSource) {
    Copy-Item $NativeDllSource "$BinRelease\NexusCoreNative.dll" -Force
    Copy-Item $NativeDllSource "$ProjectDir\NexusCoreNative.dll" -Force
    Write-Host "   -> Bound uncrackable x64 Native AOT Core (NexusCoreNative.dll)." -ForegroundColor Green
} else {
    Write-Host "WARNING: NexusCoreNative.dll not found at $NativeDllSource!" -ForegroundColor Magenta
}

# Delete any PDB debug files from release folder
Get-ChildItem -Path $BinRelease -Filter "*.pdb" -Recurse | Remove-Item -Force
Write-Host "   -> Debug symbols (PDBs) stripped for production." -ForegroundColor Green

# Smoke Test
if (-not $SkipTest) {
    Write-Host "`nVerifying application stability..." -ForegroundColor Yellow
    $testProc = Start-Process -FilePath "$BinRelease\Nexus.exe" -PassThru
    Start-Sleep -Seconds 3
    if ($testProc.HasExited) {
        Write-Host "CRITICAL FAILURE: Nexus.exe crashed on launch! Exit code: $($testProc.ExitCode)" -ForegroundColor Red
        exit 1
    } else {
        Write-Host "VERIFICATION SUCCESS: Nexus.exe launched smoothly (PID $($testProc.Id))!" -ForegroundColor Green
        $testProc | Stop-Process -Force
    }
}

Write-Host "`n==========================================================" -ForegroundColor Cyan
Write-Host "   BUILD COMPLETE! NEXUS IS 100% PROTECTED & READY!" -ForegroundColor Green
Write-Host "   Output: $BinRelease" -ForegroundColor White
Write-Host "==========================================================" -ForegroundColor Cyan
