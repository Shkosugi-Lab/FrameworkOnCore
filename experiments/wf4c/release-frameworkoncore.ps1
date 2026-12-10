# Releases FrameworkOnCore's packages of rules/packages.json's frameworkOnCoreVersion: pushes the tag
# publish/frameworkoncore-<version> on the pushed HEAD, which the packages workflow builds, tests and publishes (and the
# tools workflow smoke-tests and publishes Studio's build with). A push to main does not publish (it did: w2l.31 went out
# with a bug the Linux corpus found an hour later).
#
#   .\experiments\wf4c\release-frameworkoncore.ps1 -Status     # the checks of HEAD's commit (GitHub Actions): what passed, what failed
#   .\experiments\wf4c\release-frameworkoncore.ps1             # tag the release, once HEAD's checks passed
#
# Before tagging: the working tree clean, HEAD pushed, the version without a release, and the commit's checks passed:
# every workflow run of HEAD, and the packages workflow's latest run on main of the same packages' sources as HEAD's (a
# push that changed no package source runs no packages workflow). Run the corpus on Windows and Linux before it
# (corpus/run.ps1, -Linux): the workflows do not run it.
param([switch]$Status)
# (Continue: Windows PowerShell 5.1 makes a native command's error output an exception under Stop; failures are thrown below)
$ErrorActionPreference = 'Continue'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Push-Location $repo
try {
    $rules = Get-Content 'src\FrameworkOnCore.Converter\rules\packages.json' -Raw
    $version = [regex]::Match($rules, '"frameworkOnCoreVersion"\s*:\s*"([^"]+)"').Groups[1].Value
    $head = (git rev-parse HEAD).Trim()
    git fetch -q origin

    # The workflow runs of a commit: name, status, conclusion, url.
    function Get-Runs([string]$sha) {
        $json = gh run list --commit $sha --limit 20 --json name,status,conclusion,url,databaseId 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $json) { return @() }
        # (Windows PowerShell 5.1's ConvertFrom-Json gives an array as one object: its items taken)
        $parsed = ($json -join "`n") | ConvertFrom-Json
        return @($parsed | ForEach-Object { $_ })
    }
    function Show-Runs([string]$sha, $runs) {
        "checks of $($sha.Substring(0, 12)):"
        if ($runs.Count -eq 0) { '  (no workflow runs: none of their paths changed, or not pushed yet)' }
        foreach ($run in $runs) {
            $state = if ($run.status -ne 'completed') { $run.status } else { $run.conclusion }
            "  {0,-28} {1,-12} {2}" -f $run.name, $state, $run.url
            if ($run.conclusion -eq 'failure') {
                "      failed: gh run view $($run.databaseId) --log-failed"
            }
        }
    }
    # The packages workflow's latest run on main whose commit has HEAD's packages' sources.
    $packagePaths = @('FrameworkOnCore.Runtime', 'translations', 'experiments/wf4c/pack-frameworkoncore.ps1', 'experiments/wf4c/frameworkoncore.slnx', 'src/FrameworkOnCore.Converter/rules/packages.json')
    function Get-PackagesRun {
        $json = gh run list --workflow 'FrameworkOnCore packages' --branch main --limit 30 --json headSha,status,conclusion,url,databaseId 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $json) { return $null }
        $parsed = ($json -join "`n") | ConvertFrom-Json
        foreach ($run in @($parsed | ForEach-Object { $_ })) {
            git cat-file -e "$($run.headSha)^{commit}" 2>$null
            if ($LASTEXITCODE -ne 0) { continue }
            git diff --quiet $run.headSha $head -- @packagePaths
            if ($LASTEXITCODE -eq 0) { return $run }
        }
        return $null
    }

    $runs = Get-Runs $head
    $packages = Get-PackagesRun
    if ($Status) {
        Show-Runs $head $runs
        if ($packages) { "packages workflow for these packages' sources: $(if ($packages.status -ne 'completed') { $packages.status } else { $packages.conclusion }) ($($packages.headSha.Substring(0, 12))) $($packages.url)" }
        else { "packages workflow for these packages' sources: none yet" }
        gh release view "frameworkoncore-$version" *> $null
        "frameworkoncore-${version}: $(if ($LASTEXITCODE -eq 0) { 'released' } else { 'not released' })"
        return
    }

    if (git status --porcelain --untracked-files=no) { throw 'the working tree has changes: commit and push them first' }
    git merge-base --is-ancestor $head origin/main
    if ($LASTEXITCODE -ne 0) { throw "HEAD ($($head.Substring(0, 12))) is not on origin/main: push it first" }
    gh release view "frameworkoncore-$version" *> $null
    if ($LASTEXITCODE -eq 0) { throw "frameworkoncore-$version is released already: raise frameworkOnCoreVersion in src/FrameworkOnCore.Converter/rules/packages.json for new packages" }
    $notPassed = @($runs | Where-Object { $_.status -ne 'completed' -or $_.conclusion -ne 'success' })
    if ($notPassed.Count -gt 0) { Show-Runs $head $runs; throw "HEAD's checks have not all passed" }
    if (-not $packages -or $packages.status -ne 'completed' -or $packages.conclusion -ne 'success') {
        if ($packages) { "packages workflow: $($packages.status) $($packages.conclusion) $($packages.url)" }
        throw "the packages workflow has not passed for HEAD's packages' sources"
    }
    $tag = "publish/frameworkoncore-$version"
    git tag $tag $head
    if ($LASTEXITCODE -ne 0) { throw "could not tag $tag" }
    git push origin $tag
    if ($LASTEXITCODE -ne 0) { throw "could not push $tag" }
    "pushed $tag ($($head.Substring(0, 12))): the packages workflow publishes frameworkoncore-$version; see .\experiments\wf4c\release-frameworkoncore.ps1 -Status"
}
finally { Pop-Location }
