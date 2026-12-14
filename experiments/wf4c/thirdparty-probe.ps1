# A third-party component's sample (samples\thirdparty\<Name>: a .NET Framework 4.8 Web Forms project using the component
# the typical way) through the whole flow, for THIRD-PARTY.md's table: its packages from nuget.org (packages.config, into
# samples\thirdparty\packages: not committed), the original built with MSBuild, the analysis, the conversion with the
# default choices into a temporary folder, the converted application run on this machine (dotnet, a port of 5400-5450)
# and its pages requested. Nothing of IIS, Docker or a database server: a data provider's page shows how far it gets
# without a server (the provider loads, the connection fails).
#
#   .\experiments\wf4c\thirdparty-probe.ps1 -Name ReportViewerProbe
#   .\experiments\wf4c\thirdparty-probe.ps1 -Name ElmahProbe -Pages /Default.aspx,/elmah.axd -Port 5402
#   .\experiments\wf4c\thirdparty-probe.ps1 -Name EpplusProbe -Keep     # the conversion left in %TEMP%\foc-thirdparty\<Name>
#
# What it prints is the evidence: each step's result, each page's status, title and (an error page's) first message.
param(
    [Parameter(Mandatory = $true)][string]$Name,
    # The pages requested of the converted application (paths from its root).
    [string[]]$Pages = @('/Default.aspx'),
    [ValidateRange(5400, 5450)][int]$Port = 5400,
    # Skips the original's build (a sample whose original was built before; the analysis reads its DLLs from the packages).
    [switch]$SkipOriginal,
    # Leaves the conversion (the analysis, the converted application, the logs) in the temporary folder.
    [switch]$Keep,
    # How many characters of each page's text are shown.
    [int]$Show = 600
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$sample = Join-Path $repo "samples\thirdparty\$Name"
$projectFile = @("$Name.csproj", "$Name.vbproj") | Where-Object { Test-Path (Join-Path $sample $_) } | Select-Object -First 1
if (-not $projectFile) { throw "samples\thirdparty\$Name has no $Name.csproj or $Name.vbproj" }
$work = Join-Path ([IO.Path]::GetTempPath()) "foc-thirdparty\$Name"
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $work -Force | Out-Null

# 1. The packages of packages.config (all of them listed, as a packages.config project has them), from nuget.org into
#    the packages folder the HintPaths name (..\packages\<id>.<version>).
$packagesConfig = Join-Path $sample 'packages.config'
if (Test-Path $packagesConfig) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $packages = Join-Path (Split-Path $sample) 'packages'
    New-Item -ItemType Directory $packages -Force | Out-Null
    foreach ($package in ([xml](Get-Content $packagesConfig -Raw)).packages.package) {
        $folder = Join-Path $packages "$($package.id).$($package.version)"
        if (Test-Path $folder) { continue }
        $lower = $package.id.ToLowerInvariant()
        $nupkg = Join-Path $work "$lower.$($package.version).nupkg"
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$lower/$($package.version)/$lower.$($package.version).nupkg" -OutFile $nupkg -UseBasicParsing
        [IO.Compression.ZipFile]::ExtractToDirectory($nupkg, $folder)
        Remove-Item $nupkg
    }
}

# 2. The original, built for .NET Framework 4.8 (Visual Studio's or the Build Tools' MSBuild).
$original = 'skipped'
if (-not $SkipOriginal) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $msbuild = if (Test-Path $vswhere) { & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1 }
    if (-not $msbuild) { $msbuild = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe' }
    & $msbuild (Join-Path $sample $projectFile) /nologo /v:q /p:Configuration=Debug *> (Join-Path $work 'original-build.log')
    $original = if ($LASTEXITCODE -eq 0) { 'built' } else { 'FAILED' }
    if ($original -eq 'FAILED') { Get-Content (Join-Path $work 'original-build.log') -Tail 15 | Write-Host -ForegroundColor Red }
}
Write-Host "original build: $original"

# 3. The analysis and 4. the conversion (the default choices), the converter of this checkout.
$converter = Join-Path $repo 'src\FrameworkOnCore.Converter\bin\Debug\net10.0\FrameworkOnCore.Converter.dll'
dotnet build (Join-Path $repo 'src\FrameworkOnCore.Converter') --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'the converter does not build' }
$runtime = Join-Path $repo 'experiments\wf4c'
$analysis = Join-Path $work 'analysis'
& dotnet $converter analyze (Join-Path $sample $projectFile) --out $analysis --root $sample --runtime $runtime *> (Join-Path $work 'analyze.log')
Write-Host "analysis: exit $LASTEXITCODE"
$analysisFile = Join-Path $analysis 'api-analysis.json'
if (Test-Path $analysisFile) {
    $result = Get-Content $analysisFile -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($c in $result.components | Where-Object { $_.status -ne 'Available' }) { Write-Host "  component $($c.id): $($c.status), $($c.attentionApis) APIs, $($c.binaryReferences) DLL references" }
    foreach ($l in $result.libraries) { Write-Host "  library $($l.assembly) ($($l.origin)): $($l.count)" }
    foreach ($t in $result.thirdParty) { Write-Host "  third party $($t.id): $($t.verdict) [$($t.assemblies -join ', ')]" }
    foreach ($b in $result.binaries) { Write-Host "  dll $($b.file)$(if ($b.skipped) { ': ' + $b.skipped })" }
}

$converted = Join-Path $work 'converted'
& dotnet $converter (Join-Path $sample $projectFile) --out $converted --root $sample --runtime $runtime --deploy none *> (Join-Path $work 'convert.log')
$convertExit = $LASTEXITCODE
Write-Host "conversion: exit $convertExit"
Get-Content (Join-Path $work 'convert.log') | Where-Object { $_ -match '^\s*\[(Unsupported|Stub|Package|Config|Manual|Project)\]|error|^build' } | Where-Object { $_ -notmatch 'language-packs|Microsoft\.CodeAnalysis\.Workspaces|session state|configuration Release' } |
    Select-Object -First 60 | ForEach-Object { Write-Host "  $(if ($_.Length -gt $Show) { $_.Substring(0, $Show) + ' ...' } else { $_ })" }

# 5. The converted application on this machine, its pages requested.
$dll = Join-Path $converted "bin\$([IO.Path]::GetFileNameWithoutExtension($projectFile)).dll"
if (Test-Path $dll) {
    $env:ASPNETCORE_URLS = "http://localhost:$Port"
    $process = Start-Process dotnet -ArgumentList "`"$dll`"" -WorkingDirectory $converted -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $work 'run-out.log') -RedirectStandardError (Join-Path $work 'run-err.log')
    try {
        $up = $false
        foreach ($attempt in 1..60) {
            if ($process.HasExited) { break }
            try { $null = [Net.Sockets.TcpClient]::new('localhost', $Port); $up = $true; break } catch { Start-Sleep -Milliseconds 500 }
        }
        if (-not $up) { Write-Host 'the converted application did not start:' -ForegroundColor Red; Get-Content (Join-Path $work 'run-err.log'), (Join-Path $work 'run-out.log') -Tail 30 | Write-Host }
        else {
            foreach ($page in $Pages) {
                # curl: an error answer's body as it is (Windows PowerShell's Invoke-WebRequest gave an empty one for a 500).
                $bodyFile = Join-Path $work ("page" + ($page -replace '[^\w.]', '_') + '.html')
                $status = & curl.exe -s -o $bodyFile -w '%{http_code}' --max-time 120 "http://localhost:$Port$page"
                $body = if (Test-Path $bodyFile) { [string](Get-Content $bodyFile -Raw -Encoding UTF8) } else { '' }
                # The page's text without its markup, scripts and hidden fields: what a reader sees (an error page's message).
                $text = $body -replace '(?s)<script.*?</script>', ' ' -replace '(?s)<style.*?</style>', ' ' -replace '<input type="hidden"[^>]*>', ' ' -replace '<[^>]+>', ' ' -replace '&nbsp;', ' ' -replace '\s+', ' '
                $text = [Net.WebUtility]::HtmlDecode($text).Trim()
                Write-Host "GET $page -> $status ($($body.Length) chars)"
                Write-Host "  $($text.Substring(0, [Math]::Min($Show, $text.Length)))"
            }
        }
    }
    finally {
        # The tree: the application runs in a worker process its process starts.
        if (-not $process.HasExited) { taskkill /PID $process.Id /T /F 2>&1 | Out-Null }
    }
    $errors = Get-Content (Join-Path $work 'run-err.log') -ErrorAction SilentlyContinue
    if ($errors) { Write-Host 'stderr:'; $errors | Select-Object -First 15 | Write-Host }
}
else { Write-Host "no ${dll}: the converted application was not built" -ForegroundColor Red; Get-Content (Join-Path $work 'convert.log') -Tail 30 | Write-Host }

if ($Keep) { Write-Host "kept: $work" }
else {
    # The conversion's output is regenerable; the original's bin and obj too.
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($folder in 'bin', 'obj') { $path = Join-Path $sample $folder; if (Test-Path $path) { Remove-Item $path -Recurse -Force } }
}
