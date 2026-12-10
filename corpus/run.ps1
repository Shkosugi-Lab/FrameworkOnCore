# The verification corpus (corpus\README.md): each probe of corpus\probes.json (samples\<name>, a .NET Framework web
# application whose pages are aspects to check) as experiments\wf4c\sample-parity.ps1 checks one: converted by the
# converter as a user converts it, run on Windows, or with -Linux in the container its Dockerfile makes (one at a time),
# its database reset where it has one, its parity scenario's snapshots compared with what the original answered on IIS
# (samples\<name>\golden-webforms.json). Then the conversion's decisions against the probe's baseline
# (corpus\baseline\<name>.json: the converter's snapshot command). The results: corpus\_out\RESULTS-<platform>.md.
#
#   .\corpus\run.ps1 [-Only PageProbe,AuthProbe] [-Linux] [-UpdateBaseline] [-Resume] [-DryRun] [-SkipStaleCheck]
#
# -Resume: the probes that passed with the same inputs are not run again (a run cut short goes on where it was). Each
# probe's result is recorded as it finishes in corpus\_out\state-<platform>.json, with the inputs' key
# (experiments\wf4c\run-checks.ps1: the commit, a hash of the uncommitted changes and of _feed's packages) and the hash of
# the probe's baseline; a probe is skipped when its record passed with both the same. The skipped ones are in
# RESULTS-<platform>.md as passed (with when), counted in its "N of M".
# -DryRun: says which probes would run and which -Resume would skip, runs none.
# -SkipStaleCheck: converts even when the runtime's sources changed after experiments\wf4c\_feed's packages were made
# (else it stops: pack-frameworkoncore.ps1 first).
# -Linux: the containers of the probes a run cut short left on -Port are removed first.
#
# It fails (exit 1) when a conversion fails, a snapshot differs from IIS's, or a conversion's decisions differ from the
# baseline (-UpdateBaseline records them, once looked at). corpus\catalog.py --check is run first: a probe or a snapshot
# without its IIS answers is not the corpus's.
# (the port the golden data was recorded on: a page that shows its URL shows it; one probe at a time)
param([string[]]$Only, [switch]$Linux, [switch]$UpdateBaseline, [int]$Port = 5096, [switch]$Resume, [switch]$DryRun, [switch]$SkipStaleCheck)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out = Join-Path $PSScriptRoot '_out'
$baselines = Join-Path $PSScriptRoot 'baseline'
$parity = Join-Path $repo 'experiments\wf4c\sample-parity.ps1'
$converter = Join-Path $repo 'src\FrameworkOnCore.Converter\bin\Debug\net10.0\FrameworkOnCore.Converter.dll'
$probes = (Get-Content (Join-Path $PSScriptRoot 'probes.json') -Raw -Encoding UTF8 | ConvertFrom-Json).probes
# (-Only A,B from powershell -File is one argument "A,B": each name of each)
if ($Only) { $Only = @($Only | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
if ($Only) {
    $unknown = @($Only | Where-Object { @($probes | ForEach-Object { $_.name }) -notcontains $_ })
    if ($unknown.Count -gt 0) { throw "-Only: no such probe: $($unknown -join ', ') (corpus\probes.json)" }
    $probes = @($probes | Where-Object { $Only -contains $_.name })
}
New-Item -ItemType Directory -Force $out, $baselines | Out-Null
# The culture profile of the machine the golden data was recorded on (corpus\culture-profile.json: ja-JP and en-US, its
# defaults ja-JP), for the probes without cultures.txt: the converter's own capture is its caller's UI language's (a
# shell's made it en-US where IIS's are ja-JP).
$env:FOC_CULTURE_PROFILE = Join-Path $PSScriptRoot 'culture-profile.json'
# The probes that name their cultures (cultures.txt): theirs, captured once (corpus\cultures\<probe>.json).
$env:FOC_CULTURE_PROFILES = Join-Path $PSScriptRoot 'cultures'
foreach ($name in 'DOTNET_CLI_UI_LANGUAGE', 'VSLANG') { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }

. (Join-Path $repo 'experiments\wf4c\run-checks.ps1')
$platform = if ($Linux) { 'Linux' } else { 'Windows' }
# The inputs' key, taken once (the run writes baselines and results that are not in it), and the results recorded so far.
$key = Get-RunInputsKey
$statePath = Join-Path $out "state-$($platform.ToLowerInvariant()).json"
$state = Read-RunState $statePath
$baselineOf = { param($name) Get-RunFileHash (Join-Path $baselines "$name.json") }

if ($DryRun) {
    if ($SkipStaleCheck) { Write-Warning 'the packages would not be checked against their sources (-SkipStaleCheck)' }
    else { try { Assert-FrameworkOnCorePackagesFresh } catch { Write-Warning "the run would stop here: $($_.Exception.Message)" } }
    if ($Linux) { Remove-LeftoverProbeContainers $Port -WhatIf }
    "inputs: $key ($statePath)"
    foreach ($probe in $probes) {
        if ($Resume -and (Test-RunPassed $state $probe.name $key (& $baselineOf $probe.name))) { "skip $($probe.name) (passed $($state[$probe.name].finished))" }
        else { "run  $($probe.name)" }
    }
    exit 0
}

if ($SkipStaleCheck) { Write-Warning 'the packages were not checked against their sources (-SkipStaleCheck)' }
Assert-FrameworkOnCorePackagesFresh -Skip:$SkipStaleCheck
& python (Join-Path $PSScriptRoot 'catalog.py') --check
if ($LASTEXITCODE -ne 0) { throw 'the corpus is not whole (corpus\catalog.py --check)' }
if ($Linux) { Remove-LeftoverProbeContainers $Port }
# When this run started (experiments\wf4c\clean.ps1 removes the logs older than the last run).
[IO.File]::WriteAllText((Join-Path $out "run-started-$($platform.ToLowerInvariant()).txt"), (Get-Date).ToString('o') + "`n")

$results = [ordered]@{}
$port = $Port
foreach ($probe in $probes) {
    if ($Resume -and (Test-RunPassed $state $probe.name $key (& $baselineOf $probe.name))) {
        $kept = $state[$probe.name]
        $results[$probe.name] = [ordered]@{ Converted = $kept.result.Converted; Decisions = $kept.result.Decisions; Run = $kept.result.Run
            Detail = "$($kept.result.Detail) (passed $($kept.finished), not run again: -Resume)" }
        Write-Host ("{0}: skipped, passed {1} with the same inputs" -f $probe.name, $kept.finished)
        continue
    }
    $log = Join-Path $out "$($probe.name).$($platform.ToLowerInvariant()).log"
    $ErrorActionPreference = 'Continue'
    # The conversion's decisions, as it made them (before the application runs and writes in its folder)
    $holder = @{ Decisions = $null }
    $snapshotArguments = @('--source', (Join-Path $repo "samples\$($probe.name)"), '--baseline', (Join-Path $baselines "$($probe.name).json"),
        '--exit', 0, '--diff', (Join-Path $out "$($probe.name).decisions-diff.txt"))
    if ($UpdateBaseline) { $snapshotArguments += '--update' }
    $afterConvert = {
        param($converted)
        # (what it says kept: a difference without its file, a failure of the command itself, were told by nothing)
        & dotnet $converter snapshot $converted @snapshotArguments *>&1 | Out-File (Join-Path $out "$($probe.name).decisions.log") -Encoding utf8
        # (the command's own exit code: in this closure $LASTEXITCODE was the one of the probe before, and a probe after one
        # with known differences was told to differ from its baseline when it was the same)
        $holder.Decisions = $UpdateBaseline -or $global:LASTEXITCODE -eq 0
    }.GetNewClosure()
    # (the packages checked above, once)
    $arguments = @{ Name = $probe.name; Port = $port; AfterConvert = $afterConvert; SkipStaleCheck = $true }
    if ($Linux) { $arguments.Linux = $true } else { $arguments.Windows = $true }
    # (the probe's own output only: one that throws has no result line, and is no "OK" of the probe before it)
    $text = ''
    try { $text = & $parity @arguments *>&1 | Out-String }
    catch { $text = "$($_.Exception.Message)`n" }
    $ErrorActionPreference = 'Stop'
    [IO.File]::WriteAllText($log, $text)
    $line = ($text -split "`n" | Where-Object { $_ -match '^RESULT:' } | Select-Object -Last 1)
    $run = if ($line -match '^RESULT: OK') { 'OK' } elseif ($line) { 'FAIL' } else { 'no result' }
    # Only the probe's known differences (probes.json's known: documented, with why): as expected.
    $differing = @($text -split "`n" | Where-Object { $_ -match '^\s+NG\s+(.+?)\s*$' } | ForEach-Object { $Matches[1] })
    if ($run -eq 'FAIL' -and $probe.known -and $differing.Count -gt 0 -and -not ($differing | Where-Object { @($probe.known.snapshots) + $(if ($Linux) { @($probe.known.linux) } else { @() }) -notcontains $_ })) {
        $run = 'OK'
        $line = "$line (known: $($differing -join ', '))"
    }
    # (without a result line: what went wrong, else the output's last line: "http://localhost:5096 did not answer")
    $detail = if ($line) { "$line".Trim() } else {
        $told = @($text -split "`n" | Where-Object { $_ -match 'Exception|failed|error' } | Select-Object -First 1) + @($text -split "`n" | Where-Object { $_.Trim() } | Select-Object -Last 1)
        ("$($told | Select-Object -First 1)" -replace '\s+', ' ').Trim()
    }

    $converted = Join-Path $repo "experiments\wf4c\_samples\$($probe.name)\converted"
    $decisions = $holder.Decisions
    $result = [ordered]@{ Converted = Test-Path $converted; Decisions = [bool]$decisions; Run = $run; Detail = $detail }
    $results[$probe.name] = $result
    # Recorded at once (a run cut short keeps it), with the probe's baseline as it is now (-UpdateBaseline wrote it).
    Set-RunResult $state $statePath $probe.name $key ($result.Converted -and $result.Decisions -and $run -eq 'OK') $result (& $baselineOf $probe.name)
    Write-Host ("{0}: {1} {2}" -f $probe.name, $run, $detail)
}

$lines = @("# The corpus's results ($platform, $(Get-Date -Format 'yyyy-MM-dd HH:mm'))", '',
    '| probe | converted | decisions = baseline | answers = IIS | |', '|---|---|---|---|---|')
$failed = 0
foreach ($probe in $probes) {
    $r = $results[$probe.name]
    $ok = $r.Converted -and $r.Decisions -and $r.Run -eq 'OK'
    if (-not $ok) { $failed++ }
    $lines += "| $($probe.name) | $(if ($r.Converted) { 'yes' } else { '**no**' }) | $(if ($r.Decisions) { 'yes' } else { '**no**' }) | $(if ($r.Run -eq 'OK') { 'yes' } else { "**$($r.Run)**" }) | $($r.Detail -replace '\|', '/') |"
}
$lines += '', "$($probes.Count - $failed) of $($probes.Count) probes as their baselines and IIS."
[IO.File]::WriteAllText((Join-Path $out "RESULTS-$($platform.ToLowerInvariant()).md"), ($lines -join "`n") + "`n", (New-Object System.Text.UTF8Encoding $false))
$lines[-1]
if ($failed -gt 0) { exit 1 }
