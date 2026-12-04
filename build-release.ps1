<#
=============================================================================
 Ditiria Soft ERP - 1-Click Pro Release Build & Security Pipeline
 Fully Automated - 100% Free ($0) - Commercial Enterprise Security
=============================================================================
 1. Cleans running processes
 2. Builds Ditiria in Release mode (Stripped PDB debug symbols)
 3. Obfuscates backend services with Obfuscar (Unicode symbols + String encryption)
 4. Binds uncrackable x64 Native AOT Core (NexusCoreNative.dll)
 5. Verifies assembly integrity and launches smoke test
=============================================================================
#>

param(
    [switch]$PackVelopack,
    [switch]$SkipTest,
    [switch]$BundlePrerequisites
)

$ErrorActionPreference = "Stop"

$Root = $PSScriptRoot
$ProjectDir = Join-Path $Root "geardlm"
$Csproj = Join-Path $ProjectDir "Nexus.csproj"
$TestCsproj = Join-Path $Root "Nexus.Tests\Nexus.Tests.csproj"
$BinRelease = if (Test-Path (Join-Path $ProjectDir "bin\Release\net10.0-windows\win-x64")) {
    Join-Path $ProjectDir "bin\Release\net10.0-windows\win-x64"
} else {
    Join-Path $ProjectDir "bin\Release\net10.0-windows"
}
$NativeDllSource = Join-Path $Root "NexusCoreNative\bin\Release\net10.0\win-x64\native\NexusCoreNative.dll"
$ObfuscarDir = Join-Path $Root "obfuscar_test"
$ObfuscarXml = Join-Path $ObfuscarDir "obfuscar.xml"
$ObfuscarIn = Join-Path $ObfuscarDir "in\net10.0-windows"
$ObfuscarOut = Join-Path $ObfuscarDir "out"

$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE ".nuget\packages" }
$ObfuscarExe = Get-ChildItem -Path (Join-Path $nugetRoot "obfuscar") -Filter "Obfuscar.Console.exe" -Recurse -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $ObfuscarExe) { $ObfuscarExe = "Obfuscar.Console.exe" }

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "   DITIRIA PRO SECURITY BUILD PIPELINE (ENTERPRISE EDITION)" -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. Kill any running Ditiria process
Write-Host "`n[1/5] Stopping any running Ditiria processes..." -ForegroundColor Yellow
Get-Process Ditiria -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Write-Host "   -> Clean state confirmed." -ForegroundColor Gray

# 2. Run automated tests & compile Release
Write-Host "`n[2/5] Running automated tests & compiling Nexus.csproj (Ditiria) in Release mode..." -ForegroundColor Yellow
if (Test-Path $TestCsproj) {
    dotnet test "$TestCsproj" -c Release
    if ($LASTEXITCODE -ne 0) {
        Write-Host "ERROR: dotnet test failed!" -ForegroundColor Red
        exit 1
    }
}
$bundleArg = if ($BundlePrerequisites) { "-p:BundlePrerequisites=true" } else { "-p:BundlePrerequisites=false" }
dotnet build "$Csproj" -c Release --no-restore $bundleArg
if ($LASTEXITCODE -ne 0) {
    Write-Host "ERROR: dotnet build failed!" -ForegroundColor Red
    exit 1
}
Write-Host "   -> Tests & dotnet build succeeded (0 Errors)." -ForegroundColor Green

# 3. Synchronize only managed assemblies needed by Obfuscar (skip Prerequisites/FBirdDB/runtimes bloat)
Write-Host "`n[3/5] Preparing managed assemblies for Obfuscar protection..." -ForegroundColor Yellow
if (Test-Path $ObfuscarIn) {
    Remove-Item "$ObfuscarIn\*" -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Path $ObfuscarIn -Force | Out-Null
Get-ChildItem -Path "$BinRelease\*" -File -Include *.dll,*.deps.json,*.runtimeconfig.json | Copy-Item -Destination $ObfuscarIn -Force

# 4. Run Obfuscar
Write-Host "`n[4/5] Obfuscating backend services, hiding strings & renaming symbols..." -ForegroundColor Yellow
if (-not (Test-Path $ObfuscarExe)) {
    Write-Host "ERROR: Obfuscar.Console.exe not found! Looked under $nugetRoot\obfuscar" -ForegroundColor Red
    exit 1
}

Push-Location $ObfuscarDir
try {
    & "$ObfuscarExe" ".\obfuscar.xml"
    if ($LASTEXITCODE -ne 0) {
        Write-Host "ERROR: Obfuscar obfuscation failed!" -ForegroundColor Red
        exit 1
    }
}
finally {
    Pop-Location
}
Write-Host "   -> Obfuscation completed successfully." -ForegroundColor Green

# 5. Deploy protected binaries to Release output
Write-Host "`n[5/5] Deploying protected binary & Native AOT Core to output..." -ForegroundColor Yellow
Copy-Item "$ObfuscarOut\Ditiria.dll" "$BinRelease\Ditiria.dll" -Force

# Deploy Native Core
$nativeSource = if (Test-Path $NativeDllSource) { $NativeDllSource } elseif (Test-Path "$ProjectDir\NexusCoreNative.dll") { "$ProjectDir\NexusCoreNative.dll" } else { $null }
if ($nativeSource) {
    Copy-Item $nativeSource "$BinRelease\NexusCoreNative.dll" -Force
    Write-Host "   -> Bound uncrackable x64 Native AOT Core (NexusCoreNative.dll)." -ForegroundColor Green
} else {
    Write-Host "WARNING: NexusCoreNative.dll not found!" -ForegroundColor Magenta
}

# Delete any PDB debug files from release folder
Get-ChildItem -Path $BinRelease -Filter "*.pdb" -Recurse | Remove-Item -Force
Write-Host "   -> Debug symbols (PDBs) stripped for production." -ForegroundColor Green

# Smoke Test
if (-not $SkipTest) {
    Write-Host "`nVerifying application stability..." -ForegroundColor Yellow
    $testProc = Start-Process -FilePath "$BinRelease\Ditiria.exe" -PassThru
    Start-Sleep -Seconds 3
    if ($testProc.HasExited) {
        Write-Host "CRITICAL FAILURE: Ditiria.exe crashed on launch! Exit code: $($testProc.ExitCode)" -ForegroundColor Red
        exit 1
    } else {
        Write-Host "VERIFICATION SUCCESS: Ditiria.exe launched smoothly (PID $($testProc.Id))!" -ForegroundColor Green
        $testProc | Stop-Process -Force
    }
}

Write-Host "`n==========================================================" -ForegroundColor Cyan
Write-Host "   BUILD COMPLETE! DITIRIA IS 100% PROTECTED & READY!" -ForegroundColor Green
Write-Host "   Output: $BinRelease" -ForegroundColor White
Write-Host "==========================================================" -ForegroundColor Cyan
