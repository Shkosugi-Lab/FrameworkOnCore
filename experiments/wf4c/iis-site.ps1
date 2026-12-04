# The helpers of the scripts that run a sample on IIS and the converted application and compare them (sample-parity.ps1,
# chart-probe.ps1, load-check.ps1, the *-check.ps1 of IIS's features, tests\WebControlsParity\parity.ps1): the IIS site
# and its pool made and removed (appcmd), waiting for the site's answer, the W3C log's lines of a run, the converted
# application stopped. Dot-sourced, nothing run:
#   . (Join-Path $PSScriptRoot 'iis-site.ps1')

$IisAppcmd = Join-Path $env:SystemRoot 'System32\inetsrv\appcmd.exe'

# A site and its pool of the same name (.NET 4.0, integrated pipeline; anonymous requests run as the pool's identity),
# any earlier ones of that name removed first. -HostName: the binding's host ('' answers any). -AfterPool: run once the
# pool is there, before the site (a database login for the pool's identity). -Grant: the rights the pool's identity gets
# on the folder (icacls: M, RX; '' none). Returns the site's id (its W3C log's folder: W3SVC<id>).
function New-IisSite([string]$Name, [string]$Path, [int]$Port, [string]$HostName = '', [string]$Grant = '', [scriptblock]$AfterPool) {
    Remove-IisSite $Name
    & $IisAppcmd add apppool /name:$Name /managedRuntimeVersion:v4.0 /managedPipelineMode:Integrated | Out-Null
    if ($AfterPool) { & $AfterPool | Out-Null }
    & $IisAppcmd add site /name:$Name /physicalPath:$Path ("/bindings:http/*:{0}:{1}" -f $Port, $HostName) | Out-Null
    & $IisAppcmd set app "$Name/" /applicationPool:$Name | Out-Null
    & $IisAppcmd set config "$Name/" /section:anonymousAuthentication /userName:"" /commit:apphost | Out-Null
    if ($Grant) { & icacls $Path /grant "IIS AppPool\${Name}:(OI)(CI)($Grant)" /T /Q | Out-Null }
    & $IisAppcmd list site $Name /text:id
}

# The site and its pool removed (none there: nothing said).
function Remove-IisSite([string]$Name) {
    & $IisAppcmd delete site $Name 2>&1 | Out-Null
    & $IisAppcmd delete apppool $Name 2>&1 | Out-Null
}

# Until the site answers 200 (curl, 2 minutes at most).
function Wait-Answer([string]$Base, [string]$Path = '/Check.htm') {
    foreach ($i in 1..600) { if ((curl.exe -s -o NUL -w "%{http_code}" --max-time 120 "$Base$Path") -eq '200') { return }; Start-Sleep -Milliseconds 200 }
    throw "$Base did not answer"
}

# Until the site answers anything, an error page too (Invoke-WebRequest, 3 minutes at most).
function Wait-Site([string]$Base, [string]$Path = '/') {
    foreach ($attempt in 1..90) {
        try { Invoke-WebRequest "$Base$Path" -UseBasicParsing -TimeoutSec 60 | Out-Null; return }
        catch { if ($_.Exception.Response) { return }; Start-Sleep -Seconds 2 }
    }
    throw "$Base did not answer"
}

# A User-Agent that marks a run's requests in the logs.
function New-Marker([string]$Tool) { "$Tool/1.0 (" + [Guid]::NewGuid().ToString('N').Substring(0, 8) + ')' }

# The W3C log's lines of a run (its User-Agent, as the log writes it) under their #Fields, each an object of the fields.
# IIS holds its file open: read it shared. -MustExist: no folder is an error (otherwise no lines).
function Read-W3CLog([string]$Folder, [string]$Marker, [switch]$MustExist) {
    $ua = $Marker.Replace(' ', '+')
    $rows = @()
    $files = if ($MustExist) { Get-ChildItem $Folder -Filter 'u_ex*.log' } else { Get-ChildItem $Folder -Filter 'u_ex*.log' -ErrorAction SilentlyContinue }
    foreach ($file in $files | Sort-Object LastWriteTime) {
        $fields = $null
        $stream = [IO.FileStream]::new($file.FullName, 'Open', 'Read', 'ReadWrite, Delete')
        $text = ([IO.StreamReader]::new($stream, [Text.Encoding]::UTF8)).ReadToEnd()
        $stream.Dispose()
        foreach ($line in $text -split "`r?`n") {
            if ($line.StartsWith('#Fields: ')) { $fields = $line.Substring(9).Split(' '); continue }
            if ($line.StartsWith('#') -or -not $fields -or $line.IndexOf($ua) -lt 0) { continue }
            $values = $line.Split(' ')
            $row = [ordered]@{}
            for ($i = 0; $i -lt $fields.Length; $i++) { $row[$fields[$i]] = $values[$i] }
            $rows += [pscustomobject]$row
        }
    }
    , $rows
}

# The converted application stopped: its process tree (the worker process too: WebFormsProcess); with -Port, until the
# port is free (20 seconds at most).
function Stop-Converted([Diagnostics.Process]$Process, [int]$Port) {
    if (-not $Process.HasExited) { try { taskkill /PID $Process.Id /T /F 2>&1 | Out-Null } catch { } }
    if ($Port) { foreach ($i in 1..100) { if (-not (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)) { break }; Start-Sleep -Milliseconds 200 } }
}

# A folder removed; a file just closed may still be held a moment (the virus scanner): tried again.
function Remove-Folder([string]$Folder) {
    foreach ($attempt in 1..10) {
        if (-not (Test-Path $Folder)) { return }
        try { [IO.Directory]::Delete($Folder, $true) } catch { if ($attempt -eq 10) { throw }; Start-Sleep -Seconds 3 }
    }
}
