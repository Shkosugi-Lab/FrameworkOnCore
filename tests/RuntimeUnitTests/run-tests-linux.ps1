# Runs RuntimeUnitTests on Linux (the .NET SDK's container, tests/RuntimeUnitTests/run-tests-linux.sh) in the conditions
# that broke things only in the CI or in the converted application's container before:
#   - the sources as the CI checks them out: git archive of the tracked files (uncommitted changes included, untracked
#     files not: tests/scripts/LinuxSource.ps1), LF line ends, not the Windows working tree; the gitignored build tasks
#     (FrameworkOnCore.Runtime/lib/WebFormsForCore.Build) copied from the working tree, mounted read-only;
#   - fs.inotify.max_user_instances at 128, as on GitHub's Ubuntu runners (-InotifyInstances; the container --privileged
#     to set it). It is the Docker VM's kernel's setting, global: the script sets the previous value back when it ends,
#     and `wsl --shutdown` resets it in any case;
#   - casefs preloaded as the converted application's container preloads it (tests/RuntimeUnitTests/casefs.sh).
#   .\tests\RuntimeUnitTests\run-tests-linux.ps1 [-Filter <dotnet test --filter>] [-NoCaseFs] [-InotifyInstances 0]
# -Matrix 'culture@zone',... -Results <folder>: under each culture and time zone in turn (tests/run-matrix.ps1), each run's
# results written to the folder as linux-RuntimeUnitTests-<culture>-<zone>.trx.
# -NoCaseFs: without casefs (to tell whether a failure is casefs'). -CaseLog: casefs writes each name it found under
# another case (FOC_CASE_LOG=1). -InotifyInstances 0: the VM's limit left as it is.
# Exit code: the container's (run-tests-linux.sh: 0 when the build and the tests passed).
param([string]$Image = 'mcr.microsoft.com/dotnet/sdk:10.0', [string]$Filter, [string[]]$Matrix, [string]$Results,
    [switch]$NoCaseFs, [switch]$CaseLog, [int]$InotifyInstances = 128)
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $repo 'tests\scripts\LinuxSource.ps1')
$source = Join-Path ([IO.Path]::GetTempPath()) ('foc-linux-source-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $source | Out-Null
try {
    # What the build and the tests read (the projects side by side, as the CI builds them: System.Web links the
    # analyzers' and FrameworkOnCore.Compat's sources) and casefs' sources.
    New-LinuxSource -Repository $repo -Archive (Join-Path $source 'source.tar') -Paths @(
        'FrameworkOnCore.Runtime', 'tests/RuntimeUnitTests', 'tests/Shared', 'translations',
        'src/FrameworkOnCore.Analyzers', 'experiments/wf4c/shims/FrameworkOnCore.Compat', 'experiments/wf4c/casefs')
    if (-not $NoCaseFs) {
        # libfoccase.so as the deployed one is built: casefs/build.sh in its build image (Ubuntu 20.04's glibc; the SDK
        # image's is too new for foccase.c), from the archive's sources, before the tests' container (one at a time).
        $ErrorActionPreference = 'Continue'
        docker build -q -t foccase-build -f (Join-Path $repo 'experiments\wf4c\casefs\Dockerfile.build') (Join-Path $repo 'experiments\wf4c\casefs') | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'casefs: its build image failed' }
        docker run --rm -v "${source}:/source" foccase-build bash -c 'mkdir -p /b && tar -xf /source/source.tar -C /b experiments/wf4c/casefs && bash /b/experiments/wf4c/casefs/build.sh && cp /b/experiments/wf4c/casefs/out/linux-x64/libfoccase.so /source/' | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'casefs: libfoccase.so was not built' }
    }
    $arguments = @('--rm', '--privileged', '-m', '6g', '-v', "${source}:/source:ro", '-v', "${repo}:/repo:ro")
    if ($InotifyInstances -gt 0) { $arguments += @('-e', "INOTIFY_INSTANCES=$InotifyInstances") }
    if ($NoCaseFs) { $arguments += @('-e', 'CASEFS=0') }
    if ($CaseLog) { $arguments += @('-e', 'FOC_CASE_LOG=1') }
    if ($Filter) { $arguments += @('-e', "FILTER=$Filter") }
    if ($Matrix) {
        if (-not $Results) { throw '-Matrix needs -Results' }
        New-Item -ItemType Directory -Force $Results | Out-Null
        $arguments += @('-e', "MATRIX=$($Matrix -join ' ')", '-v', "$((Resolve-Path $Results).Path):/results")
    }
    # No double quotes in the script: Windows PowerShell passes them to docker unescaped.
    $script = @'
set -e
mkdir -p /w
tar -xf /source/source.tar -C /w
if [ -d /repo/FrameworkOnCore.Runtime/lib/WebFormsForCore.Build ]; then
  mkdir -p /w/FrameworkOnCore.Runtime/lib && cp -r /repo/FrameworkOnCore.Runtime/lib/WebFormsForCore.Build /w/FrameworkOnCore.Runtime/lib/
fi
exec bash /w/tests/RuntimeUnitTests/run-tests-linux.sh
'@ -replace "`r", ''
    docker run @arguments $Image bash -c $script
    $status = $LASTEXITCODE
}
finally { Remove-Item -Recurse -Force $source -ErrorAction SilentlyContinue }
exit $status
