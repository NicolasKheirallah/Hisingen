# Runs the named regression vectors for the P0 close-out. CI already runs the full suites;
# this filter is the fast, explicit gate to run before merging a P0-touching change.
param(
    [string]$Dotnet = 'dotnet',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $domainFilter = 'TripSegmentationTests|ChargingCostSplitTests|HistoryCostAttributionTests|HistoryAuditAndSpotTests|EnergyPricingTests|CarReportPdf'
    $persistenceFilter = 'TripHistoryStoreTests|TripHistoryPagingTests|VehicleHistoryStoreTests|TelemetryRecorderTests|ChargingSpotBackfillTests|HomeChargingSessionSinkTests|LocalDataBackupTests|HistoryFamiliesTests|HomeAssistantPlanServiceTests|HomeAssistantHttpTransportTests|DirectChargerEnergyTests|CommandRouterTests|PolestarProviderTests|VolvoProviderTests'

    $common = @('test', '-c', 'Release', '--nologo')
    if ($NoBuild) { $common += '--no-build' }

    & $Dotnet @common 'tests/Hisingen.Domain.Tests/Hisingen.Domain.Tests.csproj' --filter $domainFilter
    if ($LASTEXITCODE -ne 0) { throw "P0 Domain regression gate failed with exit code $LASTEXITCODE." }

    & $Dotnet @common 'tests/Hisingen.Persistence.Tests/Hisingen.Persistence.Tests.csproj' '-p:Platform=x64' --filter $persistenceFilter
    if ($LASTEXITCODE -ne 0) { throw "P0 Persistence regression gate failed with exit code $LASTEXITCODE." }

    Write-Host 'P0 parity regression gate passed.'
}
finally {
    Pop-Location
}
