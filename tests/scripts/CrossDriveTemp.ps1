# Runs a command with the temporary folder (TEMP, TMP) on another drive than the repository, as on GitHub's Windows
# runners: the checkout is on D:, the temporary folder on C:. Here both are on C:, which hid a converter bug (a relative
# path made between the repository and a folder under the temporary folder: no relative path exists across drives).
# The other drive is a subst of a new folder (a free letter, Z: downwards), removed with the folder when the command
# ends, failed or not. It is the drive letter that differs, as across real drives: Path.GetRelativePath, Uri's
# MakeRelativeUri and the like see two roots.
#   .\tests\scripts\CrossDriveTemp.ps1 { dotnet test tests\FrameworkOnCore.Tests --filter "FullyQualifiedName~SiteSweep" }
#   .\tests\run-tests.ps1 -Set quick -CrossDriveTemp      (the xunit projects' runs this way)
# The temporary folder is <letter>:\Temp (not the drive's root: the runners' is a folder too). MSBuild's nodes left from
# an earlier build keep their own environment; a test's process (testhost) is new and takes this one.
# Exit code: the command's ($LASTEXITCODE after it).
param([Parameter(Mandatory = $true)][scriptblock]$Command)

$ErrorActionPreference = 'Stop'
$used = @([IO.DriveInfo]::GetDrives() | ForEach-Object { $_.Name.Substring(0, 1).ToUpperInvariant() })
$letter = [char[]]'ZYXWVUTSRQPONMLKJIHGFE' | Where-Object { $used -notcontains [string]$_ } | Select-Object -First 1
if (-not $letter) { throw 'no free drive letter for subst' }
$drive = "${letter}:"
$folder = Join-Path ([IO.Path]::GetTempPath()) ('foc-crossdrive-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $folder | Out-Null
$saved = @{ TEMP = $env:TEMP; TMP = $env:TMP }
$substituted = $false
try {
    subst $drive $folder
    if ($LASTEXITCODE -ne 0) { throw "subst $drive $folder failed (exit $LASTEXITCODE)" }
    $substituted = $true
    $temp = "$drive\Temp"
    New-Item -ItemType Directory -Path $temp | Out-Null
    $env:TEMP = $temp; $env:TMP = $temp
    Write-Host "== TEMP, TMP: $temp ($drive is $folder; the repository is on $([IO.Path]::GetPathRoot($PSScriptRoot)))"
    $global:LASTEXITCODE = 0
    & $Command | Out-Host
    $status = $LASTEXITCODE
}
finally {
    $env:TEMP = $saved.TEMP; $env:TMP = $saved.TMP
    if ($substituted) { subst $drive /D | Out-Null }
    Remove-Item -Recurse -Force $folder -ErrorAction SilentlyContinue
}
exit $status
