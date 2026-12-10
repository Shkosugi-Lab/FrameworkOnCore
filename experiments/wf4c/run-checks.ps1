# Checks shared by the long verification runs (corpus\run.ps1, sample-parity.ps1, convert-corpora.ps1). Dot-sourced:
#
#   . (Join-Path $PSScriptRoot 'run-checks.ps1')
#   Assert-FrameworkOnCorePackagesFresh -Skip:$SkipStaleCheck     # before converting
#
# Stale packages: a run converts with the packages of experiments\wf4c\_feed (pack-frameworkoncore.ps1). When the packages'
# sources (frameworkoncore-version.ps1's $FrameworkOnCorePackageSources: FrameworkOnCore.Runtime, translations, the
# analyzers) changed after the newest package there was made, the run tests the runtime as it was, not as it is: it
# stops and says to pack (-SkipStaleCheck bypasses). "Changed" is git's: a file of a commit made after the package
# (committer time) or changed in the working tree (uncommitted, or new), and written after the package (its time: a
# file committed after packing it as it was packed is no change; a checkout that only touched a file is not git's change).
#
# Resumable runs: a run's results per probe or application in a state file, each with the key of the inputs it ran with
# (Get-RunInputsKey: the commit, a hash of the uncommitted changes and of the feed's packages). A run with -Resume skips
# what passed with the same key (Test-RunPassed) and records each result as it finishes (Set-RunResult), so a run cut
# short keeps what finished.

. (Join-Path $PSScriptRoot 'frameworkoncore-version.ps1')

$FrameworkOnCoreFeed = Join-Path $PSScriptRoot '_feed'

# git's output as UTF-8 lines (paths with non-ASCII characters), its stderr no error (Windows PowerShell).
function Invoke-RunCheckGit([string]$Repository, [string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $encoding = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
        $lines = @(& git -C $Repository -c core.quotepath=off @Arguments 2>$null)
        if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed ($LASTEXITCODE)" }
        $lines
    }
    finally { [Console]::OutputEncoding = $encoding }
}

# The newest package (*.nupkg) of the feed, or $null.
function Get-NewestFeedPackage([string]$Feed = $FrameworkOnCoreFeed) {
    if (-not (Test-Path $Feed)) { return $null }
    Get-ChildItem $Feed -Filter '*.nupkg' -File | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
}

# The files of the pathspecs (repository-relative, '/') that changed after $Since (UTC): committed after it, or
# uncommitted (changed, new, removed), and written after it (a file still there; a removed one counts).
function Get-ChangedSourcesSince([string]$Repository, [datetime]$Since, [string[]]$Pathspecs = $FrameworkOnCorePackageSources) {
    $unix = [DateTimeOffset]::new($Since.ToUniversalTime()).ToUnixTimeSeconds()
    $candidates = New-Object 'System.Collections.Generic.SortedSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    # The commits after it (git log --since: their committer time), their files.
    $committed = Invoke-RunCheckGit $Repository (@('log', "--since=@$unix", '--format=', '--name-only', '--') + $Pathspecs)
    foreach ($path in $committed) { if ($path) { [void]$candidates.Add($path) } }
    # The working tree's: changed or removed against HEAD (staged or not), and new files.
    foreach ($path in (Invoke-RunCheckGit $Repository (@('diff', '--name-only', 'HEAD', '--') + $Pathspecs))) { if ($path) { [void]$candidates.Add($path) } }
    foreach ($path in (Invoke-RunCheckGit $Repository (@('ls-files', '--others', '--exclude-standard', '--') + $Pathspecs))) { if ($path) { [void]$candidates.Add($path) } }
    $changed = @()
    foreach ($path in $candidates) {
        $full = Join-Path $Repository ($path -replace '/', '\')
        $item = Get-Item -LiteralPath $full -ErrorAction SilentlyContinue
        # Written before the package: as it was packed (committed after packing it, or a commit of the time before).
        if ($item -and $item.LastWriteTimeUtc -le $Since.ToUniversalTime()) { continue }
        $changed += $path
    }
    $changed
}

# Stops when the packages' sources changed after the newest package of the feed was made (pack-frameworkoncore.ps1 was
# not run since). No feed: the converter takes the published packages of the version (RuntimeSetup), a warning only.
# (-Skip: nothing checked, nothing said; the script given -SkipStaleCheck says it once.)
function Assert-FrameworkOnCorePackagesFresh([switch]$Skip, [string]$Repository = $FrameworkOnCoreRepository, [string]$Feed = $FrameworkOnCoreFeed) {
    if ($Skip) { return }
    $package = Get-NewestFeedPackage $Feed
    if (-not $package) {
        Write-Warning "no package in $Feed (the converter takes the published ones): the runtime's sources are not what runs"
        return
    }
    $changes = @(Get-ChangedSourcesSince $Repository $package.LastWriteTimeUtc)
    if ($changes.Count -eq 0) { return }
    $shown = ($changes | Select-Object -First 15) -join "`n  "
    $more = if ($changes.Count -gt 15) { "`n  and $($changes.Count - 15) more" } else { '' }
    throw @"
The FrameworkOnCore packages are older than their sources: these changed after the newest package of the feed was made ($($package.Name), $($package.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))):
  $shown$more
The run would test the runtime as it was. Pack it first: .\experiments\wf4c\pack-frameworkoncore.ps1
(or run with -SkipStaleCheck when these changes do not matter to the run).
"@
}

# What the runs record their results against: the commit and a hash of what is not committed (the working tree's
# changes against HEAD, its new files' names, sizes and times, the feed's packages' names, sizes and times). The runs'
# own outputs that are tracked (the probes' baselines, the corpora's, the samples' results.<platform>.*) are not in
# it: a run writes them, and the key would differ from the one it started with.
function Get-RunInputsKey([string]$Repository = $FrameworkOnCoreRepository, [string]$Feed = $FrameworkOnCoreFeed) {
    $excluded = @('--', '.', ':(exclude)corpus/baseline', ':(exclude)corpora/regression', ':(exclude,glob)samples/*/results.*')
    $commit = (Invoke-RunCheckGit $Repository @('rev-parse', 'HEAD') | Select-Object -First 1).Trim()
    $text = New-Object System.Text.StringBuilder
    foreach ($line in (Invoke-RunCheckGit $Repository (@('diff', 'HEAD', '--binary') + $excluded))) { [void]$text.Append($line).Append("`n") }
    [void]$text.Append("`0untracked`n")
    foreach ($path in (Invoke-RunCheckGit $Repository (@('ls-files', '--others', '--exclude-standard') + $excluded))) {
        $item = Get-Item -LiteralPath (Join-Path $Repository ($path -replace '/', '\')) -ErrorAction SilentlyContinue
        if ($item) { [void]$text.Append("$path $($item.Length) $($item.LastWriteTimeUtc.Ticks)`n") }
    }
    [void]$text.Append("`0feed`n")
    if (Test-Path $Feed) {
        foreach ($package in (Get-ChildItem $Feed -File | Sort-Object Name)) { [void]$text.Append("$($package.Name) $($package.Length) $($package.LastWriteTimeUtc.Ticks)`n") }
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = -join ($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text.ToString())) | ForEach-Object { $_.ToString('x2') }) }
    finally { $sha.Dispose() }
    "$commit+$($hash.Substring(0, 16))"
}

# Removes the containers of the probes (w2l-<name>) that a run cut short left behind on the port: a container still
# holding it makes the next ones' "docker run" fail ("port is already allocated"). The ones on other ports are another
# run's. -WhatIf: says which, removes none. Docker not running: nothing.
function Remove-LeftoverProbeContainers([int]$Port, [switch]$WhatIf) {
    $ErrorActionPreference = 'Continue'
    $names = @(docker ps -a --filter 'name=^w2l-' --format '{{.Names}}' 2>$null | Where-Object { $_ })
    if ($LASTEXITCODE -ne 0) { return }
    foreach ($name in $names) {
        $bindings = "$(docker inspect --format '{{json .HostConfig.PortBindings}}' $name 2>$null)"
        if ($bindings -notmatch ('"HostPort"\s*:\s*"' + $Port + '"')) { continue }
        if ($WhatIf) { Write-Host "would remove the container $name left on port $Port"; continue }
        Write-Host "removing the container $name left on port $Port"
        cmd /c "docker rm -f $name" 2>&1 | Out-Null
    }
}

# A file's SHA-256 (the inputs of one probe beside the key: its baseline), '' when there is none.
function Get-RunFileHash([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return '' }
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

# The state file: { "<name>": { key, extra, ok, finished, result } }, as a hashtable of the records.
function Read-RunState([string]$Path) {
    $state = @{}
    if (Test-Path -LiteralPath $Path) {
        $json = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($json) { foreach ($property in $json.PSObject.Properties) { $state[$property.Name] = $property.Value } }
    }
    $state
}

# Whether $Name passed with the same key (and the same extra inputs).
function Test-RunPassed([hashtable]$State, [string]$Name, [string]$Key, [string]$Extra = '') {
    $record = $State[$Name]
    [bool]($record -and $record.ok -and $record.key -eq $Key -and "$($record.extra)" -eq $Extra)
}

# Records $Name's result and writes the state file at once (written to a temporary file and moved over: a run killed while
# writing leaves the one before).
function Set-RunResult([hashtable]$State, [string]$Path, [string]$Name, [string]$Key, [bool]$Ok, $Result, [string]$Extra = '') {
    $State[$Name] = [pscustomobject][ordered]@{ key = $Key; extra = $Extra; ok = $Ok; finished = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); result = $Result }
    $sorted = [ordered]@{}
    foreach ($name in ($State.Keys | Sort-Object)) { $sorted[$name] = $State[$name] }
    $folder = Split-Path $Path
    if ($folder) { New-Item -ItemType Directory -Force $folder | Out-Null }
    $temporary = "$Path.tmp"
    [IO.File]::WriteAllText($temporary, ($sorted | ConvertTo-Json -Depth 6) + "`n", (New-Object System.Text.UTF8Encoding $false))
    if (Test-Path -LiteralPath $Path) { [IO.File]::Replace($temporary, $Path, [NullString]::Value) } else { [IO.File]::Move($temporary, $Path) }
}
