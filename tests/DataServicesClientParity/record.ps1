# Records the goldens of the WCF Data Services client parity cases on .NET Framework 4.8: starts the parity service
# (Service\: WCF Data Services 5.8.5, OData V1-V3, self-hosted on http://localhost:5151/parity.svc/), runs every case
# through the recording wire (http://localhost:5150/) with Microsoft.Data.Services.Client 5.8.5 (net40: v5) and with
# .NET Framework's own System.Data.Services.Client 4.0 (V4\: v4), and writes golden\cases.v4.json, cases.v5.json (what
# each case observed), wire.v4.json, wire.v5.json (each request and response, as sent) and api.v4.txt, api.v5.txt (each
# client's API). tests/FrameworkOnCore.Tests (DataServicesClientParityTests) replays those responses to the port and
# compares. Windows only (net48; the service registers its address with HTTP.sys: run as an administrator).
#
#   .\tests\DataServicesClientParity\record.ps1 [-Port 5150] [-ServicePort 5151]
param([int]$Port = 5150, [int]$ServicePort = 5151)
$ErrorActionPreference = 'Stop'
foreach ($project in 'Service\DataServicesClientParity.Service.csproj', 'V4\DataServicesClientParity.V4.csproj') {
    dotnet build (Join-Path $PSScriptRoot $project) -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw "build failed: $project" }
}
dotnet build (Join-Path $PSScriptRoot 'DataServicesClientParity.csproj') -f net48 -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'build failed: DataServicesClientParity' }

$out = Join-Path ([IO.Path]::GetTempPath()) 'foc-dataservices-parity-net48'
$service = Start-Process (Join-Path $PSScriptRoot 'Service\bin\Debug\net48\DataServicesClientParity.Service.exe') "http://localhost:$ServicePort/parity.svc/" -PassThru -WindowStyle Hidden
try {
    $deadline = (Get-Date).AddSeconds(30)
    while ($true) {
        try { Invoke-WebRequest "http://localhost:$ServicePort/parity.svc/" -UseBasicParsing | Out-Null; break }
        catch { if ((Get-Date) -gt $deadline) { throw 'the parity service did not start' }; Start-Sleep -Milliseconds 300 }
    }
    $programs = @{
        v5 = Join-Path $PSScriptRoot 'bin\Debug\net48\DataServicesClientParity.exe'
        v4 = Join-Path $PSScriptRoot 'V4\bin\Debug\net48\DataServicesClientParity.V4.exe'
    }
    foreach ($flavor in 'v4', 'v5') {
        & $programs[$flavor] --flavor $flavor --service "localhost:$ServicePort" --port $Port --out $out
        if ($LASTEXITCODE -ne 0) { throw "the $flavor cases failed to run" }
    }
}
finally { Stop-Process $service -Force -ErrorAction SilentlyContinue }

New-Item -ItemType Directory "$PSScriptRoot\golden" -Force | Out-Null
foreach ($flavor in 'v4', 'v5') {
    foreach ($file in "cases.$flavor.json", "wire.$flavor.json", "api.$flavor.txt") { Copy-Item (Join-Path $out $file) (Join-Path "$PSScriptRoot\golden" $file) -Force }
}
"goldens -> $PSScriptRoot\golden"
