# The sources a local Linux test run builds, as the CI checks them out: dot-sourced by the scripts that run tests in the
# .NET SDK's container (tests/RuntimeUnitTests/run-tests-linux.ps1, tests/FrameworkOnCore.Tests/run-tests-linux.ps1).
# They copied the Windows working tree into the container before: its files have CRLF line ends where core.autocrlf
# checks them out so, the CI's checkout LF (.gitattributes' eol aside), and a test that passed here failed there.
#   . tests\scripts\LinuxSource.ps1
#   New-LinuxSource -Repository <repo> -Paths <pathspecs> -Archive <file.tar>
# The archive holds the tracked files as they are now, committed or not: `git stash create` makes a commit of the
# working tree's tracked files (staged and unstaged changes) without touching the stash list (no entry is stored), and
# `git archive` writes that commit's tree; with no change it is HEAD's. Line ends as a Linux checkout has them:
# core.autocrlf off and core.eol lf for this command only (a .gitattributes eol=crlf still gives CRLF, as on Linux).
# Untracked files are not in it, as they are not in the CI's checkout: a new file the tests need must be added
# (`git add`: staged is enough, stash create takes the index). Those under the paths are listed as a warning.
# Gitignored inputs (FrameworkOnCore.Runtime/lib/WebFormsForCore.Build, experiments/wf4c/_feed, which the CI downloads
# from its build job) are not in git: the scripts copy them from the working tree, mounted read-only.

function New-LinuxSource([string]$Repository, [string[]]$Paths, [string]$Archive) {
    # git's warnings on stderr (line ends) are not errors here: the exit codes are checked (Windows PowerShell 5.1 makes
    # native stderr an error record under 'Stop').
    $ErrorActionPreference = 'Continue'
    $commit = git -C $Repository stash create
    if ($LASTEXITCODE -ne 0) { throw 'git stash create failed' }
    if (-not $commit) { $commit = 'HEAD' }
    git -C $Repository -c core.autocrlf=false -c core.eol=lf archive --format=tar -o $Archive $commit -- @Paths
    if ($LASTEXITCODE -ne 0) { throw "git archive failed (exit $LASTEXITCODE)" }
    $untracked = @(git -C $Repository ls-files --others --exclude-standard -- @Paths)
    if ($untracked.Count) {
        Write-Warning ("untracked files are not in the Linux run's sources (as not in the CI's checkout; git add them to " +
            "include them): " + (($untracked | Select-Object -First 20) -join ', ') + $(if ($untracked.Count -gt 20) { ", ... ($($untracked.Count))" }))
    }
    $label = if ($commit -eq 'HEAD') { 'HEAD' } else { "HEAD with the uncommitted changes of tracked files ($($commit.Substring(0, 10)))" }
    Write-Host "== Linux sources: git archive of $label, $([int]((Get-Item $Archive).Length / 1MB)) MB"
}
