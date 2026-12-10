# Lists what the verification runs left that can be made again, with its size, and deletes it with -Apply:
#
#   .\experiments\wf4c\clean.ps1             # lists only
#   .\experiments\wf4c\clean.ps1 -Apply      # deletes what it listed
#   .\experiments\wf4c\clean.ps1 -RealApps   # the real applications' working folders too (listed; deleted with -Apply)
#
#   experiments\wf4c\_samples        the samples' conversions and IIS copies (sample-parity.ps1, corpus\run.ps1)
#   corpus\_out                      the logs older than the last run of their platform (run-started-<platform>.txt, written
#                                    by corpus\run.ps1); RESULTS-*.md and the -Resume state files are kept
#   experiments\wf4c\_linux          the corpora's and Linux runs' logs (its tracked script and the state files kept)
#   %TEMP%\foc-*                     the tests' sites and folders, older than 3 hours (a running test's are newer)
#   Docker                           the stopped w2l-* containers and the dangling images, when Docker is running
#   -RealApps: experiments\wf4c\<name> and <name>.original* of corpora.json (be, wt, mojo, dnn, ...): the conversions and
#                                    the original builds (minutes to an hour to build again: convert-corpora.ps1)
#
# A file git tracks is never deleted (a folder with one is emptied of the rest). The paths are given to .NET with the
# \\?\ prefix: a conversion's folders (git worktrees, node_modules, deep packages) are longer than MAX_PATH.
param([switch]$Apply, [switch]$RealApps, [int]$TempHours = 3,
    # (the repository to clean: this one's by default)
    [string]$Repository = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path)

$ErrorActionPreference = 'Stop'
$Repository = (Resolve-Path $Repository).Path
$wf4c = Join-Path $Repository 'experiments\wf4c'

function Get-LongPath([string]$Path) { if ($Path.StartsWith('\\?\')) { $Path } elseif ($Path.StartsWith('\\')) { '\\?\UNC\' + $Path.Substring(2) } else { '\\?\' + $Path } }

# A folder deleted with what is in it; read-only files (a git repository's objects in a test's folder) made writable first,
# as Directory.Delete refuses them ("Access to the path ... is denied").
function Remove-Folder([string]$Path) {
    $long = Get-LongPath $Path
    try { [IO.Directory]::Delete($long, $true); return } catch [UnauthorizedAccessException] { }
    foreach ($file in [IO.Directory]::EnumerateFiles($long, '*', [IO.SearchOption]::AllDirectories)) {
        $attributes = [IO.File]::GetAttributes($file)
        if ($attributes -band [IO.FileAttributes]::ReadOnly) { [IO.File]::SetAttributes($file, $attributes -band -bnot [IO.FileAttributes]::ReadOnly) }
    }
    [IO.Directory]::Delete($long, $true)
}

# A file's or a folder's size in bytes (what can be read of it).
function Get-Size([string]$Path) {
    $long = Get-LongPath $Path
    if ([IO.File]::Exists($long)) { return (New-Object IO.FileInfo $long).Length }
    [long]$total = 0
    try { foreach ($file in (New-Object IO.DirectoryInfo $long).EnumerateFiles('*', [IO.SearchOption]::AllDirectories)) { $total += $file.Length } }
    catch { Write-Warning "${Path}: not all of it was read ($($_.Exception.Message))" }
    $total
}

function Format-Size([long]$Bytes) {
    if ($Bytes -ge 1GB) { '{0:N1} GB' -f ($Bytes / 1GB) } elseif ($Bytes -ge 1MB) { '{0:N1} MB' -f ($Bytes / 1MB) } else { '{0:N0} KB' -f ($Bytes / 1KB) }
}

# The files git tracks under a folder of the repository (full paths, lower case), to keep them.
function Get-TrackedFiles([string]$Folder) {
    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    if (-not $Folder.StartsWith($Repository, [StringComparison]::OrdinalIgnoreCase)) { return ,$set }
    $relative = $Folder.Substring($Repository.Length).TrimStart('\')
    $ErrorActionPreference = 'Continue'
    $encoding = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
        foreach ($path in @(git -C $Repository -c core.quotepath=off ls-files -- $relative 2>$null)) {
            if ($path) { [void]$set.Add((Join-Path $Repository ($path -replace '/', '\'))) }
        }
    }
    finally { [Console]::OutputEncoding = $encoding }
    ,$set
}

$items = New-Object System.Collections.Generic.List[object]
function Add-Item([string]$What, [string]$Path, [scriptblock]$Delete) {
    $items.Add([pscustomobject]@{ What = $What; Path = $Path; Bytes = [long](Get-Size $Path); Delete = $Delete })
}

# A folder's contents but what git tracks and what $Keep keeps: the folder itself when nothing of it is kept, else its
# children (recursively where a child folder holds something kept).
function Add-Folder([string]$What, [string]$Folder, [scriptblock]$Keep) {
    if (-not [IO.Directory]::Exists((Get-LongPath $Folder))) { return }
    $tracked = Get-TrackedFiles $Folder
    $holds = {
        param($path)
        foreach ($file in $tracked) { if ($file -eq $path -or $file.StartsWith($path + '\', [StringComparison]::OrdinalIgnoreCase)) { return $true } }
        $false
    }
    $walk = {
        param($folder, $whole)
        if ($whole -and -not (& $holds $folder)) {
            $kept = if (-not $Keep) { @() } else { @((New-Object IO.DirectoryInfo (Get-LongPath $folder)).EnumerateFiles('*', [IO.SearchOption]::AllDirectories) | Where-Object { & $Keep $_.FullName.Substring(4) }) }
            if ($kept.Count -eq 0) { Add-Item $What $folder { param($path) Remove-Folder $path }; return }
        }
        foreach ($child in (New-Object IO.DirectoryInfo (Get-LongPath $folder)).EnumerateFileSystemInfos()) {
            $path = $child.FullName.Substring(4)
            if ($child -is [IO.DirectoryInfo]) { & $walk $path $true }
            elseif (-not $tracked.Contains($path) -and -not ($Keep -and (& $Keep $path))) { Add-Item $What $path { param($path) [IO.File]::Delete((Get-LongPath $path)) } }
        }
    }
    & $walk $Folder $true
}

# The samples' conversions.
Add-Folder 'sample conversions' (Join-Path $wf4c '_samples')

# The corpus's logs older than the last run of their platform; the ones of no platform (decisions) older than the last run.
$out = Join-Path $Repository 'corpus\_out'
if (Test-Path $out) {
    $started = @{}
    foreach ($marker in (Get-ChildItem $out -Filter 'run-started-*.txt' -File)) { $started[$marker.BaseName.Substring('run-started-'.Length)] = $marker.LastWriteTime }
    if ($started.Count -eq 0) { Write-Host "corpus\_out: no run-started-<platform>.txt yet (corpus\run.ps1 writes it): its logs are kept" }
    else {
        $newest = ($started.Values | Sort-Object -Descending | Select-Object -First 1)
        foreach ($file in (Get-ChildItem $out -File)) {
            if ($file.Name -like 'RESULTS-*' -or $file.Name -like 'state-*' -or $file.Name -like 'run-started-*') { continue }
            $platform = if ($file.Name -match '\.(windows|linux)\.[^.]+$') { $Matches[1] } else { $null }
            $since = if ($platform) { $started[$platform] } else { $newest }
            if ($since -and $file.LastWriteTime -lt $since) { Add-Item 'corpus logs of earlier runs' $file.FullName { param($path) [IO.File]::Delete((Get-LongPath $path)) } }
        }
    }
}

# The corpora's and Linux runs' logs (its tracked script kept; the -Resume state kept).
Add-Folder 'run logs (_linux)' (Join-Path $wf4c '_linux') { param($path) (Split-Path $path -Leaf) -like 'state-*.json' }

# The tests' folders in %TEMP%.
$cutoff = (Get-Date).AddHours(-$TempHours)
foreach ($folder in (Get-ChildItem $env:TEMP -Directory -Filter 'foc-*' -ErrorAction SilentlyContinue)) {
    if ($folder.LastWriteTime -lt $cutoff) { Add-Item "test folders in %TEMP% (older than $TempHours h)" $folder.FullName { param($path) Remove-Folder $path } }
}

# The real applications' working folders: only when asked.
if ($RealApps) {
    $names = @((Get-Content (Join-Path $wf4c 'corpora.json') -Raw -Encoding UTF8 | ConvertFrom-Json).PSObject.Properties.Name | Where-Object { $_ -notlike '_*' })
    foreach ($folder in (Get-ChildItem $wf4c -Directory)) {
        foreach ($name in $names) {
            if ($folder.Name -eq $name -or $folder.Name -match "^$([regex]::Escape($name))\.original(-\d{8}-\d{6}(-\d+)?)?$") { Add-Folder "real application ($name)" $folder.FullName }
        }
    }
}

# Docker's: when it runs.
$docker = @()
$ErrorActionPreference = 'Continue'
$containers = @(docker ps -a --filter 'name=^w2l-' --filter 'status=exited' --filter 'status=created' --filter 'status=dead' --format '{{.Names}}|{{.Size}}' 2>$null | Where-Object { $_ })
$dockerRuns = $LASTEXITCODE -eq 0
$images = if ($dockerRuns) { @(docker images --filter 'dangling=true' --format '{{.ID}}|{{.Size}}' 2>$null | Where-Object { $_ }) } else { @() }
$ErrorActionPreference = 'Stop'
if (-not $dockerRuns) { Write-Host 'Docker is not running: its containers and images not looked at' }
foreach ($line in $containers) { $name, $size = $line -split '\|', 2; $docker += [pscustomobject]@{ What = 'stopped container'; Id = $name; Size = $size; Command = 'rm' } }
foreach ($line in $images) { $id, $size = $line -split '\|', 2; $docker += [pscustomobject]@{ What = 'dangling image'; Id = $id; Size = $size; Command = 'image rm' } }

# The list, and the deletion.
[long]$total = 0
foreach ($item in $items) {
    $total += $item.Bytes
    '{0,10}  {1,-40}  {2}' -f (Format-Size $item.Bytes), $item.What, $item.Path
}
foreach ($entry in $docker) { '{0,10}  {1,-40}  {2}' -f $entry.Size, "Docker: $($entry.What)", $entry.Id }
"total: $(Format-Size $total) in $($items.Count) items$(if ($docker) { ", and $($docker.Count) of Docker's" })$(if (-not $RealApps) { ' (the real applications not counted: -RealApps)' })"
if (-not $Apply) { 'nothing deleted (-Apply deletes it)'; return }

$failed = 0
foreach ($item in $items) {
    try { & $item.Delete $item.Path }
    catch { $failed++; Write-Warning "$($item.Path): $($_.Exception.Message)" }
}
foreach ($entry in $docker) {
    $ErrorActionPreference = 'Continue'
    cmd /c "docker $($entry.Command) $($entry.Id)" 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { $failed++; Write-Warning "docker $($entry.Command) $($entry.Id) failed" }
    $ErrorActionPreference = 'Stop'
}
"deleted$(if ($failed) { "; $failed not deleted (above)" })"
