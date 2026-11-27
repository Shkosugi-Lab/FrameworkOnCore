# Records IIS's answers to the control sweep's cases (tests/RuntimeUnitTests/Web/ControlSweep: SweepCatalog, the site
# SweepSite) into golden\<Control>.json.gz beside this script: the oracle ControlSweepTests compares the port with.
#
# Re-record (Windows with IIS 10 and ASP.NET 4.8; an elevated PowerShell, from the repository's root):
#   powershell -ExecutionPolicy Bypass -File tests/RuntimeUnitTests/Web/ControlSweep/record.ps1 [-Control GridView,Menu] [-Port 5120]
# It makes a throwaway site (its own application pool, integrated mode, .NET 4.0) on 127.0.0.1:<Port> over a folder in
# %TEMP% (IIS's users given its reading and the pool its writing: App_Code is compiled there), runs the test
# ControlSweepTests.Record against it (FOC_SWEEP_RECORD=port;folder;controls: it writes the site into the folder and sends
# every case), then removes the site, the pool and the folder. The other sites are not touched.
param(
    [string[]]$Control = @(),
    [int]$Port = 5120,
    [string]$Name = 'agent-controls-sweep'
)
$ErrorActionPreference = 'Stop'
$appcmd = Join-Path $env:windir 'system32\inetsrv\appcmd.exe'
if (-not (Test-Path $appcmd)) { throw 'IIS is not installed (no appcmd.exe)' }
$repository = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$project = Join-Path $repository 'tests\RuntimeUnitTests\RuntimeUnitTests.csproj'
$Control = @($Control | ForEach-Object { $_ -split ',' } | Where-Object { $_ })

$root = Join-Path $env:TEMP ($Name + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $root | Out-Null
& icacls $root /grant 'IIS_IUSRS:(OI)(CI)RX' 'IUSR:(OI)(CI)RX' | Out-Null
try {
    & $appcmd add apppool /name:$Name /managedRuntimeVersion:v4.0 /managedPipelineMode:Integrated | Out-Null
    & icacls $root /grant "IIS AppPool\${Name}:(OI)(CI)M" | Out-Null
    & $appcmd add site /name:$Name "/bindings:http/127.0.0.1:${Port}:" /physicalPath:$root | Out-Null
    & $appcmd set app "$Name/" /applicationPool:$Name | Out-Null
    & $appcmd start site /site.name:$Name | Out-Null
    $env:FOC_SWEEP_RECORD = "$Port;$root;$($Control -join ',')"
    # (dotnet's build warnings on its error stream are not this script's errors)
    $ErrorActionPreference = 'Continue'
    & dotnet test $project -nologo -v q --filter 'FullyQualifiedName~ControlSweepTests.Record'
    $exit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($exit -ne 0) { throw "the recording failed ($exit)" }
}
finally {
    $ErrorActionPreference = 'Continue'
    Remove-Item Env:FOC_SWEEP_RECORD -ErrorAction SilentlyContinue
    & $appcmd stop site /site.name:$Name | Out-Null
    & $appcmd delete site $Name | Out-Null
    & $appcmd delete apppool $Name | Out-Null
    Start-Sleep -Seconds 2
    if (Test-Path $root) { Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue }
    Write-Host "removed: site and application pool $Name, $root"
}
