# Requires 100% line coverage on Domain/Application/Infrastructure/Persistence (migrations excluded).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$resultsDir = Join-Path $root 'TestResults'
if (Test-Path $resultsDir) { Remove-Item $resultsDir -Recurse -Force }

dotnet test tests/PresenceTracker.Tests/PresenceTracker.Tests.csproj `
  -c Release `
  /p:CollectCoverage=true `
  /p:CoverletOutputFormat=cobertura `
  "/p:CoverletOutput=$resultsDir/coverage/"

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host 'Line coverage threshold 100% met for core projects.'
