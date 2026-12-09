# Runs Stryker.NET mutation testing against each core project (excludes WinForms / migrations).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$toolDir = Join-Path $env:USERPROFILE '.dotnet\tools'
if (Test-Path $toolDir) {
    $env:PATH = "$toolDir;$env:PATH"
}

$hasStryker = $false
try {
    $null = Get-Command dotnet-stryker -ErrorAction Stop
    $hasStryker = $true
} catch {
    $list = dotnet tool list -g 2>&1 | Out-String
    $hasStryker = $list -match 'dotnet-stryker'
}

if (-not $hasStryker) {
    Write-Host 'Installing Stryker.NET global tool...'
    dotnet tool install -g dotnet-stryker --version 4.5.1
    $env:PATH = "$toolDir;$env:PATH"
}

$projects = @(
    'src/PresenceTracker.Domain/PresenceTracker.Domain.csproj',
    'src/PresenceTracker.Application/PresenceTracker.Application.csproj',
    'src/PresenceTracker.Infrastructure/PresenceTracker.Infrastructure.csproj',
    'src/PresenceTracker.Persistence/PresenceTracker.Persistence.csproj'
)

foreach ($project in $projects) {
    Write-Host "=== Stryker: $project ==="
    dotnet stryker `
        --config-file stryker-config.json `
        --project $project `
        --test-project tests/PresenceTracker.Tests/PresenceTracker.Tests.csproj `
        --reporter progress `
        --reporter cleartext `
        --reporter html
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Stryker failed for $project (exit $LASTEXITCODE)."
        exit $LASTEXITCODE
    }
}

Write-Host 'Stryker mutation testing passed for all core projects.'
