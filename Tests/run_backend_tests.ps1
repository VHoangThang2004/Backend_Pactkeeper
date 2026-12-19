<#
.SYNOPSIS
    Runs the full Backend_Pactkeeper automated xUnit test suite (Unit + API Integration + System E2E/NFR).
.DESCRIPTION
    Uses Release configuration with UseAppHost=false so running tests never conflicts with
    a locally running Debug instance of GameInventoryApi.exe.
    Outputs TRX results to Tests/TestResults/backend_results.trx and Cobertura coverage XML.
#>
[CmdletBinding()]
param(
    [string]$Filter = ""
)

$ErrorActionPreference = "Stop"
$testsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$testProj = Join-Path $testsDir "GameInventoryApi.Tests\GameInventoryApi.Tests.csproj"
$resultsDir = Join-Path $testsDir "TestResults"

if (-not (Test-Path $resultsDir)) {
    New-Item -ItemType Directory -Path $resultsDir | Out-Null
}

Write-Host "=== Running Backend_Pactkeeper Automated Test Suite ===" -ForegroundColor Cyan
Write-Host "Project : $testProj"
Write-Host "Output  : $resultsDir\backend_results.trx"

$argsList = @(
    "test", $testProj,
    "-c", "Release",
    "-p:UseAppHost=false",
    "--results-directory", $resultsDir,
    "--logger", "trx;LogFileName=backend_results.trx",
    "--collect:XPlat Code Coverage",
    "--verbosity", "normal"
)

if (-not [string]::IsNullOrWhiteSpace($Filter)) {
    $argsList += @("--filter", $Filter)
}

& dotnet @argsList
$exitCode = $LASTEXITCODE

if ($exitCode -ne 0) {
    Write-Host "Tests failed with exit code $exitCode." -ForegroundColor Red
    exit $exitCode
}

$trxPath = Join-Path $resultsDir "backend_results.trx"
if (Test-Path $trxPath) {
    [xml]$trx = Get-Content $trxPath
    $c = $trx.TestRun.ResultSummary.Counters
    Write-Host ""
    Write-Host "=== Summary (backend_results.trx) ===" -ForegroundColor Green
    Write-Host ("Total: {0} | Passed: {1} | Failed: {2} | Skipped: {3}" -f $c.total, $c.passed, $c.failed, $c.notExecuted)
}
exit 0
