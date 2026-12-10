# Runs FrameworkOnCore.Tests on Linux (the .NET SDK's container): the compatibility assembly's helpers behave by
# platform (separators, the case of names, URIs, the Windows identity). The projects it builds are copied in, without
# their build output.
#   .\tests\FrameworkOnCore.Tests\run-tests-linux.ps1 [-SqlServer]
# -SqlServer: SQL Server in a container too (w2l-sql, as run-linux.ps1 keeps it), for the LINQ to SQL
# port's database tests (FOC_TEST_SQLSERVER); without it they are skipped.
# -Filter: those tests only (dotnet test --filter), each failure's message written out.
# -DrawingBackend libgdiplus: System.Drawing over libgdiplus instead of SkiaSharp, the default (FOC_DRAWING_BACKEND); -GdipTrace <file>: the
# GDI+ functions the tests called, with how many times, written to the file (FOC_GDIP_TRACE). With either, the Chart
# control's parity program (built against the packages) runs on the port as built here. -ParityStrict: the parity
# suites without Linux's known differences (FOC_PARITY_STRICT), to see how far its drawing is from .NET Framework's.
# -Matrix 'culture@zone',...: the tests run under each culture and time zone in turn (tests/Shared/TestEnvironment.cs's
# FOC_TEST_CULTURE, and TZ: 'tr-TR@America/Los_Angeles', 'invariant@UTC'), SqlClientTests' too unless -Filter; each
# run's results written to -Results <folder> as linux-<project>-<culture>-<zone>.trx (tests/run-matrix.ps1).
# The CI's conditions: the sources are git archive's of the tracked files (uncommitted changes included, untracked files
# not; LF line ends), not the Windows working tree (tests/scripts/LinuxSource.ps1); the gitignored build tasks and _feed
# are copied from the working tree. -InotifyInstances (128 by default, 0: left as it is): fs.inotify.max_user_instances
# of GitHub's Ubuntu runners, set in the Docker VM's kernel for the run (the container --privileged; a global setting,
# set back at the end, reset by `wsl --shutdown` in any case: tests/RuntimeUnitTests/run-tests-linux.sh).
# Exit code: 0 when the builds and every test run passed (each project runs even when one before failed); otherwise 1.
param([string]$Image = 'mcr.microsoft.com/dotnet/sdk:10.0', [switch]$SqlServer, [string]$Filter,
    [ValidateSet('', 'libgdiplus', 'skia')][string]$DrawingBackend, [string]$GdipTrace, [switch]$ParityStrict,
    [string[]]$Matrix, [string]$Results, [int]$InotifyInstances = 128)
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $repo 'tests\scripts\LinuxSource.ps1')
$arguments = @()
if ($SqlServer) {
    . (Join-Path $repo 'experiments\wf4c\w2l-sql.ps1')
    Start-W2lSql
    $sqlPassword = $W2lSqlPassword
    $arguments = @('--network', 'w2l', '-e', "FOC_TEST_SQLSERVER=Data Source=w2l-sql;Initial Catalog=master;User ID=sa;Password=$sqlPassword;TrustServerCertificate=True")
}
if ($Matrix) {
    if (-not $Results) { throw '-Matrix needs -Results' }
    New-Item -ItemType Directory -Force $Results | Out-Null
    $arguments += @('-e', "MATRIX=$($Matrix -join ' ')", '-v', "$((Resolve-Path $Results).Path):/results")
}
$drawing = [bool]($DrawingBackend -or $GdipTrace)
if ($DrawingBackend) { $arguments += @('-e', "FOC_DRAWING_BACKEND=$DrawingBackend") }
if ($ParityStrict) { $arguments += @('-e', 'FOC_PARITY_STRICT=1') }
if ($GdipTrace) {
    $traceDir = Split-Path ([IO.Path]::GetFullPath($GdipTrace))
    New-Item -ItemType Directory -Force $traceDir | Out-Null
    Remove-Item $GdipTrace -ErrorAction SilentlyContinue
    $arguments += @('-v', "${traceDir}:/trace", '-e', "FOC_GDIP_TRACE=/trace/$(Split-Path $GdipTrace -Leaf)")
}
$script = @'
set -e
# System.Drawing's Linux implementation (the port) draws with SkiaSharp (fontconfig, the fonts), libgdiplus on request.
apt-get update -qq >/dev/null 2>&1 && apt-get install -y -qq --no-install-recommends libgdiplus fonts-liberation2 tzdata >/dev/null 2>&1
__INOTIFY__
# The sources: git archive of the tracked files (New-LinuxSource, below), as the CI checks them out.
mkdir -p /w && tar -xf /source/source.tar -C /w
# The gitignored inputs, from the working tree (the CI downloads them from its build job): the build tasks the ports'
# projects import (FakeStrongName), and FrameworkOnCore's packages: the Chart control's and the mobile controls' parity
# programs reference the port as converted applications do.
mkdir -p /w/FrameworkOnCore.Runtime/lib && cp -r /repo/FrameworkOnCore.Runtime/lib/WebFormsForCore.Build /w/FrameworkOnCore.Runtime/lib/
mkdir -p /w/experiments/wf4c/_feed && cp /repo/experiments/wf4c/_feed/*.nupkg /w/experiments/wf4c/_feed/
cd /w
__DRAWING__
# From here each command's own status is taken: both projects run, the exit code is 1 when either failed.
set +e
failed=0
if [ -z ${MATRIX:+x} ]; then
dotnet test tests/FrameworkOnCore.Tests/FrameworkOnCore.Tests.csproj -nologo -v q __NOBUILD__ __FILTER__ || failed=1
__SQLCLIENT__
exit $failed
fi
# The matrix: built once, then run under each culture and zone (FOC_TEST_TZ too: an unknown zone fails the run).
projects=tests/FrameworkOnCore.Tests/FrameworkOnCore.Tests.csproj
__MATRIXSQL__
for p in $projects; do
  dotnet build $p -nologo -v q 2>&1 | grep -E ' error '
  if [ ${PIPESTATUS[0]} -ne 0 ]; then echo $p: the build failed; exit 1; fi
done
for entry in $MATRIX; do
  culture=${entry%@*}; zone=${entry#*@}
  for p in $projects; do
    n=$(basename $p .csproj)
    echo == $n culture=$culture TZ=$zone
    FOC_TEST_CULTURE=$culture TZ=$zone FOC_TEST_TZ=$zone dotnet test $p --no-build -nologo __FILTER__ --logger trx\;LogFileName=/results/linux-$n-$culture-${zone//\//_}.trx 2>&1 | grep -E '^\s+Failed |Passed!|Failed!| error ' | awk 'NR <= 300'
    if [ ${PIPESTATUS[0]} -ne 0 ]; then failed=1; fi
  done
done
exit $failed
'@ -replace "`r", ''
$script = $script.Replace('__DRAWING__', $(if ($drawing) { @'
dotnet build tests/FrameworkOnCore.Tests/FrameworkOnCore.Tests.csproj -nologo -v q
for f in $(find tests/FrameworkOnCore.Tests/bin -path '*DataVisualizationParityData/program/runtimes/unix/*' -name System.Drawing.Common.dll); do
  cp FrameworkOnCore.Runtime/src/WebFormsForCore.Drawing.Common/bin/unix/*/net10.0/System.Drawing.Common.dll $f
done
# The port's SkiaSharp beside the program, listed in its deps.json (the packages it was built with have none; no
# double quotes here: Windows PowerShell passes them to docker unescaped).
for p in $(find tests/FrameworkOnCore.Tests/bin -type d -path '*DataVisualizationParityData/program'); do
  t=$(dirname $(find tests/FrameworkOnCore.Tests/bin -name SkiaSharp.dll -not -path '*DataVisualizationParityData*' | head -1))
  cp $t/SkiaSharp.dll $p/ && cp $t/runtimes/linux-x64/native/libSkiaSharp.so $p/
  sed -i -e '0,/.\.NETCoreApp,Version=v10\.0.: {/s//\x22.NETCoreApp,Version=v10.0\x22: { \x22FocSkiaSharp\/1.0.0\x22: { \x22runtime\x22: { \x22SkiaSharp.dll\x22: {} }, \x22native\x22: { \x22libSkiaSharp.so\x22: {} } },/' \
         -e '0,/.libraries.: {/s//\x22libraries\x22: { \x22FocSkiaSharp\/1.0.0\x22: { \x22type\x22: \x22project\x22, \x22serviceable\x22: false, \x22sha512\x22: \x22\x22 },/' $p/DataVisualizationParity.deps.json
done
'@ -replace "`r", '' } else { '' }))
# The runners' inotify limit, as tests/RuntimeUnitTests/run-tests-linux.sh sets it (set back when the container's shell exits).
$script = $script.Replace('__INOTIFY__', $(if ($InotifyInstances -gt 0) { @"
inotify_previous=`$(cat /proc/sys/fs/inotify/max_user_instances)
echo $InotifyInstances > /proc/sys/fs/inotify/max_user_instances || { echo fs.inotify.max_user_instances could not be set: the container is not --privileged; exit 2; }
trap 'echo `$inotify_previous > /proc/sys/fs/inotify/max_user_instances' EXIT
echo fs.inotify.max_user_instances: $InotifyInstances, was `$inotify_previous
"@ -replace "`r", '' } else { '' }))
$script = $script.Replace('__NOBUILD__', $(if ($drawing) { '--no-build' } else { '' }))
$script = $script.Replace('__FILTER__', $(if ($Filter) { "--filter '$Filter' --logger 'console;verbosity=normal'" } else { '' }))
# The System.Data.SqlClient port's tests (Microsoft's functional tests and |DataDirectory|'s, with their TDS server) on
# the managed SNI, Linux's; with -Filter, FrameworkOnCore.Tests' only.
$script = $script.Replace('__MATRIXSQL__', $(if ($Filter) { '' } else { 'projects=$projects\ tests/SqlClientTests/SqlClientTests.csproj' }))
$script = $script.Replace('__SQLCLIENT__', $(if ($Filter) { '' } else { 'dotnet test tests/SqlClientTests/SqlClientTests.csproj -nologo -v q || failed=1' }))
$source = Join-Path ([IO.Path]::GetTempPath()) ('foc-linux-source-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $source | Out-Null
try {
    # The projects it builds, what their csproj read from their parents (FrameworkOnCoreVersion.props: the version of
    # rules/packages.json; VersionInfo.cs; FrameworkOnCore.Translations.targets), and of the translations those of the
    # ports only (the translation tests check each one against its sources: the others are not here).
    $paths = @('src/FrameworkOnCore.Analyzers', 'src/FrameworkOnCore.BehaviorAnalyzers', 'src/FrameworkOnCore.Analysis',
        'src/FrameworkOnCore.Converter', 'src/FrameworkOnCore.Studio', 'experiments/wf4c/shims/FrameworkOnCore.Compat',
        'tests/FrameworkOnCore.Tests', 'tests/Shared', 'tests/Parity.Core', 'tests/DataLinqParity', 'tests/DrawingParity',
        'tests/DataVisualizationParity', 'tests/MobileParity', 'tests/DataServicesClientParity', 'tests/SqlClientTests',
        'FrameworkOnCore.Runtime/src/WebFormsForCore.Data.Linq', 'FrameworkOnCore.Runtime/src/WebFormsForCore.Data.Services.Client',
        'FrameworkOnCore.Runtime/src/WebFormsForCore.Data.SqlClient', 'FrameworkOnCore.Runtime/src/WebFormsForCore.Drawing.Common',
        'FrameworkOnCore.Runtime/src/SigningKey', 'experiments/wf4c/FrameworkOnCoreVersion.props',
        'FrameworkOnCore.Runtime/src/VersionInfo.cs', 'FrameworkOnCore.Runtime/src/FrameworkOnCore.Translations.targets',
        'translations/sources.json',
        # The samples the behaviour analysis' tests analyze (BehaviorAnalysisTests: the repository found by its samples).
        'samples/BclProbe', 'samples/DataFileProbe')
    # Those that have translations only (git archive fails on a pathspec that matches nothing).
    foreach ($assembly in 'System.Drawing.Common', 'System.Data.SqlClient', 'System.Data.Linq') {
        $glob = ":(glob)translations/*/$assembly/**"
        if (git -C $repo ls-files -- $glob) { $paths += $glob }
    }
    New-LinuxSource -Repository $repo -Paths $paths -Archive (Join-Path $source 'source.tar')
    docker run --rm --privileged @arguments -v "${source}:/source:ro" -v "${repo}:/repo:ro" $Image bash -c $script
    $status = $LASTEXITCODE
}
finally { Remove-Item -Recurse -Force $source -ErrorAction SilentlyContinue }
# The container's exit code: 0 when everything built and passed, 1 when a build or a test run failed.
exit $status
