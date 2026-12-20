$ErrorActionPreference = 'Stop'

$PackageRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$Timestamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$Destination = Join-Path (Split-Path -Parent $PackageRoot) "PS4_Xbox360_Porting_Studio_WorkingCopy_$Timestamp"

if (Test-Path -LiteralPath $Destination) {
    throw "Destination already exists; refusing to overwrite: $Destination"
}

New-Item -ItemType Directory -Path $Destination | Out-Null
foreach ($Name in @('PortingStudio', 'Tests', 'DemoAssets')) {
    $Source = Join-Path $PackageRoot $Name
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        throw "Required package folder is missing: $Source"
    }
    Copy-Item -LiteralPath $Source -Destination $Destination -Recurse
}
foreach ($Name in @('README.md', 'CHANGELOG.md', 'BUILD-STATUS.md', 'DEVELOPER-HANDOFF.md', 'REQUIREMENTS-COVERAGE.md', 'MODIFIED-FILES.md', 'Install-UpdatedProject.ps1')) {
    $Source = Join-Path $PackageRoot $Name
    if (Test-Path -LiteralPath $Source -PathType Leaf) {
        Copy-Item -LiteralPath $Source -Destination $Destination
    }
}

Write-Host "Created a separate working copy: $Destination" -ForegroundColor Green

$Dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $Dotnet) {
    Write-Warning '.NET SDK was not found. The source copy is ready, but build and tests were not run.'
    exit 0
}

Push-Location $Destination
try {
    Write-Host 'Building WPF application...' -ForegroundColor Cyan
    & dotnet build '.\PortingStudio\PortingStudio.csproj'
    if ($LASTEXITCODE -ne 0) { throw "Application build failed with exit code $LASTEXITCODE" }

    Write-Host 'Running custom regression harness...' -ForegroundColor Cyan
    & dotnet run --project '.\Tests\PortingStudio.RegressionTests.csproj' -- '.\DemoAssets\PortingStudioDemoGame'
    if ($LASTEXITCODE -ne 0) { throw "Regression runner failed with exit code $LASTEXITCODE" }

    Write-Host 'Build and regression runner completed successfully.' -ForegroundColor Green
}
finally {
    Pop-Location
}
