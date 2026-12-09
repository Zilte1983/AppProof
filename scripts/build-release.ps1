[CmdletBinding()]
param(
    [string]$Version,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $repoRoot 'src\AppProof\AppProof.csproj'
$slnPath = Join-Path $repoRoot 'AppProof.sln'
$issPath = Join-Path $repoRoot 'installer\AppProof.iss'

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$csproj = Get-Content -Path $csprojPath -Raw -Encoding UTF8
    $Version = ($csproj.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not determine <Version> from $csprojPath."
    }
}

$distDir = Join-Path $repoRoot ("dist\v$Version")
$stageDir = Join-Path $repoRoot 'dist\_stage'
$fdStageDir = Join-Path $stageDir 'framework-dependent'
$scStageDir = Join-Path $stageDir 'self-contained'

Write-Host "=== AppProof v$Version Release Build ===" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host "`n[1/5] Running Release tests..." -ForegroundColor Yellow
    & dotnet test $slnPath -c Release /p:TreatWarningsAsErrors=true
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet test failed with exit code $LASTEXITCODE."
    }
}

if (Test-Path $stageDir) { Remove-Item -Path $stageDir -Recurse -Force }
if (Test-Path $distDir) { Remove-Item -Path $distDir -Recurse -Force }
New-Item -ItemType Directory -Path $fdStageDir -Force | Out-Null
New-Item -ItemType Directory -Path $scStageDir -Force | Out-Null
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

Write-Host "`n[2/5] Publishing lightweight portable (framework-dependent, requires .NET 10)..." -ForegroundColor Yellow
& dotnet publish $csprojPath -c Release -r win-x64 `
    --self-contained false `
    -p:PublishSingleFile=true `
    -p:Version=$Version `
    /p:TreatWarningsAsErrors=true `
    -o $fdStageDir
if ($LASTEXITCODE -ne 0) {
    throw "Framework-dependent publish failed with exit code $LASTEXITCODE."
}

$portableLightPath = Join-Path $distDir "AppProof-Portable-$Version-x64.exe"
Copy-Item -Path (Join-Path $fdStageDir 'AppProof.exe') -Destination $portableLightPath -Force

Write-Host "`n[3/5] Publishing standalone portable (self-contained, includes .NET 10)..." -ForegroundColor Yellow
& dotnet publish $csprojPath -c Release -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:Version=$Version `
    /p:TreatWarningsAsErrors=true `
    -o $scStageDir
if ($LASTEXITCODE -ne 0) {
    throw "Self-contained publish failed with exit code $LASTEXITCODE."
}

$portableStandalonePath = Join-Path $distDir "AppProof-Portable-Standalone-$Version-x64.exe"
Copy-Item -Path (Join-Path $scStageDir 'AppProof.exe') -Destination $portableStandalonePath -Force

Write-Host "`n[4/5] Building smart Inno Setup installer..." -ForegroundColor Yellow
$iscc = Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -First 1
if (-not $iscc) {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    $iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) was not found. Install Inno Setup 6 or add ISCC.exe to PATH."
}

& $iscc `
    "/DMyAppVersion=$Version" `
    "/DPublishDir=$fdStageDir" `
    "/DOutputDirPath=$distDir" `
    $issPath
if ($LASTEXITCODE -ne 0) {
    throw "ISCC failed with exit code $LASTEXITCODE."
}

$setupPath = Join-Path $distDir "AppProof-Setup-$Version-x64.exe"
if (-not (Test-Path $setupPath)) {
    throw "Expected installer output not found at $setupPath."
}

Write-Host "`n[5/5] Writing SHA256SUMS.txt and cleaning up staging..." -ForegroundColor Yellow
$releaseFiles = @(
    $setupPath,
    $portableStandalonePath,
    $portableLightPath
)

$checksumLines = foreach ($file in $releaseFiles) {
    $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $file)"
}

$checksumsPath = Join-Path $distDir 'SHA256SUMS.txt'
[System.IO.File]::WriteAllLines($checksumsPath, $checksumLines, (New-Object System.Text.UTF8Encoding($false)))

if (Test-Path $stageDir) { Remove-Item -Path $stageDir -Recurse -Force }

Write-Host "`nRelease artifacts ready in: $distDir" -ForegroundColor Green
foreach ($file in $releaseFiles) {
    $info = Get-Item $file
    $sizeMb = [Math]::Round($info.Length / 1MB, 2)
    Write-Host ("  - {0,-44} {1,6:N2} MB" -f $info.Name, $sizeMb)
}
Write-Host "  - SHA256SUMS.txt"
