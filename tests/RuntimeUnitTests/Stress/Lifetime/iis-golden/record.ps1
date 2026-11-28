# Records what the lifetime tests' scenarios (tests/RuntimeUnitTests/Stress/Lifetime: LifetimeScenarios over LifetimeSite's
# files) see on IIS into lifetime.json beside this script: the oracle LifetimeTests compares the port with.
#
# Re-record (Windows with IIS 10 and ASP.NET 4.8; an elevated PowerShell, from the repository's root; about 12 minutes):
#   powershell -ExecutionPolicy Bypass -File tests/RuntimeUnitTests/Stress/Lifetime/iis-golden/record.ps1
#   ... -Only "session|cache"      the scenarios whose names have one of the words (the others kept)
#   ... -Check                     compared with lifetime.json instead of written (IIS seeing the same again)
# It makes a throwaway site (its own application pool, integrated mode, .NET 4.0) on a port of 127.0.0.1 (-Port, a free
# one by default) over a folder in %TEMP% (the pool's identity given its changing: the site writes App_Data), runs the
# test LifetimeTests.Record against it (FOC_IIS_LIFETIME=port;folder;pool), then removes the site, the pool and the
# folder. The other sites are not touched. Review the diff of lifetime.json before committing it.
param(
    [string]$Name = 'foc-iis-lifetime',
    [int]$Port = 0,
    [string]$Only = '',
    [switch]$Check
)
$ErrorActionPreference = 'Stop'
$appcmd = Join-Path $env:windir 'system32\inetsrv\appcmd.exe'
if (-not (Test-Path $appcmd)) { throw 'IIS is not installed (no appcmd.exe)' }
$repository = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..\..')).Path
$project = Join-Path $repository 'tests\RuntimeUnitTests\RuntimeUnitTests.csproj'

if ($Port -eq 0) {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start(); $Port = $listener.LocalEndpoint.Port; $listener.Stop()
}

$root = Join-Path $env:TEMP ($Name + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    & $appcmd add apppool /name:$Name /managedRuntimeVersion:v4.0 /managedPipelineMode:Integrated | Out-Null
    & icacls $root /grant "IIS AppPool\${Name}:(OI)(CI)M" 'IUSR:(OI)(CI)RX' | Out-Null
    & $appcmd add site /name:$Name "/bindings:http/127.0.0.1:${Port}:" /physicalPath:$root | Out-Null
    & $appcmd set app "$Name/" /applicationPool:$Name | Out-Null
    & $appcmd start site /site.name:$Name | Out-Null
    $env:FOC_IIS_LIFETIME = "$Port;$root;$Name"
    if ($Only) { $env:FOC_IIS_LIFETIME_ONLY = $Only }
    if ($Check) { $env:FOC_IIS_LIFETIME_CHECK = '1' }
    # (dotnet's build warnings on its error stream are not this script's errors)
    $ErrorActionPreference = 'Continue'
    & dotnet test $project -nologo -v q --filter "FullyQualifiedName~LifetimeTests.Record" --logger "console;verbosity=detailed"
    $exit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($exit -ne 0) { throw "the recording failed ($exit)" }
}
finally {
    $ErrorActionPreference = 'Continue'
    foreach ($variable in 'FOC_IIS_LIFETIME', 'FOC_IIS_LIFETIME_ONLY', 'FOC_IIS_LIFETIME_CHECK') { Remove-Item "Env:$variable" -ErrorAction SilentlyContinue }
    & $appcmd stop site /site.name:$Name | Out-Null
    & $appcmd delete site $Name | Out-Null
    & $appcmd stop apppool /apppool.name:$Name | Out-Null
    & $appcmd delete apppool $Name | Out-Null
    # The pool's workers ended too: one still ending (the recycle of the last scenario lets its requests complete) keeps
    # taking the requests of HTTP.sys's queue of the pool's name, and a next run's site of the same name was answered by
    # it, from the old folder.
    Get-CimInstance Win32_Process -Filter "Name='w3wp.exe'" | Where-Object { $_.CommandLine -match ('-ap "' + [regex]::Escape($Name) + '"') } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2
    if (Test-Path $root) { Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue }
    Write-Host "removed: site and application pool $Name, $root"
}
