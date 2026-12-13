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

    # On a clean tree the solution build (-p:Platform=x64) emits this project (net10.0, no
    # windows TFM) to bin/Release, not bin/x64/Release, so the x64 apphost that
    # `dotnet test -p:Platform=x64 --no-build` starts is missing. A direct x64 csproj
    # build emits that apphost; build only this project when it is absent.
    $persistenceHost = 'tests/Hisingen.Persistence.Tests/bin/x64/Release/net10.0/Hisingen.Persistence.Tests.exe'
    if (-not (Test-Path -LiteralPath $persistenceHost -PathType Leaf)) {
        Write-Host "P0 Persistence x64 test host missing at '$persistenceHost'; building it directly."
        & $Dotnet build 'tests/Hisingen.Persistence.Tests/Hisingen.Persistence.Tests.csproj' -c Release '-p:Platform=x64' --nologo
        if ($LASTEXITCODE -ne 0) { throw "P0 Persistence x64 test host build failed with exit code $LASTEXITCODE." }
        if (-not (Test-Path -LiteralPath $persistenceHost -PathType Leaf)) {
            throw "P0 Persistence x64 test host was not found at '$persistenceHost' after building 'tests/Hisingen.Persistence.Tests/Hisingen.Persistence.Tests.csproj' with -p:Platform=x64."
        }
    }

    & $Dotnet @common 'tests/Hisingen.Persistence.Tests/Hisingen.Persistence.Tests.csproj' '-p:Platform=x64' --filter $persistenceFilter
    if ($LASTEXITCODE -ne 0) { throw "P0 Persistence regression gate failed with exit code $LASTEXITCODE." }

    Write-Host 'P0 parity regression gate passed.'
}
finally {
    Pop-Location
}
