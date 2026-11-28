# Records IIS's answers to URL Rewrite's outbound rules (OutboundTests: the site Outbound/OutboundSite, a folder for each
# set of rules) into iis-outbound.json beside this script, and the site's server settings into iis-outbound-profile.config
# (as the converter's --iis-profile gives them: the port runs the site with them).
#
# Record again (Windows with IIS 10, ASP.NET 4.8, URL Rewrite 2.1, static and dynamic compression; an elevated PowerShell,
# from the repository's root):
#   powershell -ExecutionPolicy Bypass -File tests/RuntimeUnitTests/Security/iis-golden/outbound.ps1 [-Name foc-iis-outbound] [-Port 0]
# It makes a throwaway site (its own application pool, integrated mode, .NET 4.0) on 127.0.0.1 (a free port unless -Port)
# over a folder in %TEMP%, runs the test OutboundTests.Record against it (FOC_IIS_OUTBOUND=port;folder), captures the
# site's settings (experiments/wf4c/capture-iis.ps1), then removes the site, the pool and the folder. The other sites are
# not touched. Review the diff of iis-outbound.json before committing it.
param(
    [string]$Name = 'foc-iis-outbound',
    [int]$Port = 0
)
$ErrorActionPreference = 'Stop'
$appcmd = Join-Path $env:windir 'system32\inetsrv\appcmd.exe'
if (-not (Test-Path $appcmd)) { throw 'IIS is not installed (no appcmd.exe)' }
if (-not (Test-Path (Join-Path $env:windir 'system32\inetsrv\rewrite.dll'))) { throw 'URL Rewrite is not installed (no rewrite.dll)' }
$repository = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$project = Join-Path $repository 'tests\RuntimeUnitTests\RuntimeUnitTests.csproj'

if ($Port -eq 0) {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start(); $Port = $listener.LocalEndpoint.Port; $listener.Stop()
}

$root = Join-Path $env:TEMP ($Name + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $root | Out-Null
& icacls $root /grant 'IIS_IUSRS:(OI)(CI)RX' 'IUSR:(OI)(CI)RX' | Out-Null
try {
    & $appcmd add apppool /name:$Name /managedRuntimeVersion:v4.0 /managedPipelineMode:Integrated | Out-Null
    & $appcmd add site /name:$Name "/bindings:http/127.0.0.1:${Port}:" /physicalPath:$root | Out-Null
    & $appcmd set app "$Name/" /applicationPool:$Name | Out-Null
    & $appcmd start site /site.name:$Name | Out-Null
    $env:FOC_IIS_OUTBOUND = "$Port;$root"
    $ErrorActionPreference = 'Continue'
    & dotnet test $project -nologo -v q --filter 'FullyQualifiedName~OutboundTests.Record'
    $exit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($exit -ne 0) { throw "the recording failed ($exit)" }
    $profile = Join-Path $PSScriptRoot 'iis-outbound-profile.config'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repository 'experiments\wf4c\capture-iis.ps1') -Site $Name -Out $profile
    if ($LASTEXITCODE -ne 0) { throw 'the site''s settings could not be captured' }
    $text = [IO.File]::ReadAllText($profile).Replace($root, '{root}').Replace("127.0.0.1:${Port}:", '127.0.0.1:{port}:').Replace($Name, 'foc-iis-outbound').Replace($env:COMPUTERNAME, '{machine}')
    [IO.File]::WriteAllText($profile, $text.Replace("`r`n", "`n"), (New-Object System.Text.UTF8Encoding $false))
}
finally {
    $ErrorActionPreference = 'Continue'
    Remove-Item Env:FOC_IIS_OUTBOUND -ErrorAction SilentlyContinue
    & $appcmd stop site /site.name:$Name | Out-Null
    & $appcmd delete site $Name | Out-Null
    & $appcmd delete apppool $Name | Out-Null
    Start-Sleep -Seconds 2
    if (Test-Path $root) { Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue }
    Write-Host "removed: site and application pool $Name, $root"
}
