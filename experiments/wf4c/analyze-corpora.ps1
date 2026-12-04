# Analyzes the corpora (corpora\work) with the converter's analyze: the .NET Framework APIs each uses, their counts, what
# .NET 10 has of them. Writes _analysis\<name>\api-analysis.json and API-ANALYSIS.md; prints each one's summary.
#   .\experiments\wf4c\analyze-corpora.ps1 [-Only be,wt]
param([string[]]$Only = @('be', 'wt', 'mojo', 'yaf', 'dnn', 'n2', 'imis', 'nop', 'mvcmovie', 'nop390', 'contoso'))

$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $repo
# The corpora (corpora.json): repository, web project, configuration (Debug if none).
$corpora = Get-Content (Join-Path $PSScriptRoot 'corpora.json') -Raw -Encoding UTF8 | ConvertFrom-Json
dotnet build src\FrameworkOnCore.Converter\FrameworkOnCore.Converter.csproj -v q -nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'converter build failed' }
$converter = 'src\FrameworkOnCore.Converter\bin\Debug\net10.0\FrameworkOnCore.Converter.dll'
foreach ($name in $Only) {
    $root, $project, $configuration = $corpora.$name.root, $corpora.$name.project, $(if ($corpora.$name.configuration) { $corpora.$name.configuration } else { 'Debug' })
    $out = Join-Path $PSScriptRoot "_analysis\$name"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $output = dotnet $converter analyze "corpora\work\$root\$project" --out $out --root "corpora\work\$root" --configuration $configuration 2>&1
    $output | Set-Content (Join-Path $PSScriptRoot "_analysis\$name.log")
    "=== $name ($([int]$watch.Elapsed.TotalSeconds)s, exit $LASTEXITCODE): $($output | Select-Object -Last 1)"
}
