<#
.SYNOPSIS
  Files QA findings as GitHub issues with the gh CLI. Dot-source it:  . qa/tools/issues.ps1
  Needs `gh auth status` to be logged in; the repository is the one the current git checkout points at.

  Typical flow (what the qa-engineer agent does at the end of a run):
    Initialize-QaLabels
    $art = Publish-QaArtifacts -RunDir qa/reports/2026-10-09-1100        # screenshots/logs -> a branch, returns link prefixes
    New-QaIssue -Id QA-001 -Title '...' -Type defect -Severity S2 -Area 'body' -BodyFile <run>/issues/QA-001.md
  Add -DryRun to see what would be created without creating anything.
#>

function Initialize-QaLabels {
    # Labels used on QA issues. 'bug' (GitHub's default label) marks defects.
    $labels = [ordered]@{
        'qa' = '5319e7'; 'deviation' = 'fbca04'; 'gap' = 'c5def5'
        'severity: S1' = 'b60205'; 'severity: S2' = 'd93f0b'; 'severity: S3' = 'fbca04'; 'severity: S4' = '0e8a16'
    }
    foreach ($name in $labels.Keys) { gh label create $name --color $labels[$name] --force 2>&1 | Out-Null }
}

function Publish-QaArtifacts {
    # Pushes <RunDir>/artifacts to a branch `qa-artifacts/<run>` WITHOUT touching the working checkout (a throw-away repo in
    # %TEMP% is pushed), so issues can link to the screenshots and logs. Returns @{ Branch; Blob = '<url prefix>' } -
    # an image is  ![alt]($($art.Blob)/QA-001-1.png?raw=true) .
    param([Parameter(Mandatory)] [string] $RunDir, [switch] $DryRun)
    $run = Split-Path $RunDir -Leaf
    $repo = gh repo view --json nameWithOwner -q .nameWithOwner
    $branch = "qa-artifacts/$run"
    $result = @{ Branch = $branch; Blob = "https://github.com/$repo/blob/$branch" }
    if ($DryRun) { Write-Host "[dry run] would push $RunDir/artifacts to $branch"; return $result }

    $tmp = Join-Path ([IO.Path]::GetTempPath()) "qa-artifacts-$(Get-Random)"
    New-Item -ItemType Directory $tmp | Out-Null
    Copy-Item (Join-Path $RunDir 'artifacts/*') $tmp -Recurse
    Push-Location $tmp
    try {
        git init -q
        git add -A
        git -c user.name='qa-engineer' -c user.email='qa-engineer@users.noreply.github.com' commit -q -m "QA artifacts for run $run"
        git push -q "https://github.com/$repo.git" "HEAD:refs/heads/$branch" 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "could not push $branch" }
    }
    finally { Pop-Location; Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    $result
}

function New-QaIssue {
    # Creates one issue ("QA-001: title"). Skips (returns the existing URL) when an issue with the same title text already exists,
    # so re-running a report never duplicates; if the same bug is still present in a later run, comment on the old issue instead.
    param(
        [Parameter(Mandatory)] [string] $Id,
        [Parameter(Mandatory)] [string] $Title,
        [Parameter(Mandatory)] [ValidateSet('defect', 'deviation', 'gap')] [string] $Type,
        [Parameter(Mandatory)] [ValidateSet('S1', 'S2', 'S3', 'S4')] [string] $Severity,
        [Parameter(Mandatory)] [string] $BodyFile,
        [string] $Area = '',
        [switch] $DryRun
    )
    $existing = gh issue list --state all --label qa --search "`"$Title`" in:title" --json number,title,url | ConvertFrom-Json |
        Where-Object { $_.title -like "*$Title" } | Select-Object -First 1
    if ($existing) { Write-Host "exists: $($existing.url)"; return $existing.url }

    $labels = @('qa', "severity: $Severity")
    $labels += if ($Type -eq 'defect') { 'bug' } else { $Type }
    if ($Area) { $a = "area: $Area"; gh label create $a --color ededed --force 2>&1 | Out-Null; $labels += $a }
    $args = @('issue', 'create', '--title', "${Id}: $Title", '--body-file', $BodyFile)
    foreach ($l in $labels) { $args += @('--label', $l) }
    if ($DryRun) { Write-Host "[dry run] gh $($args -join ' ')"; return $null }
    $url = (gh @args).Trim()
    Write-Host "created: $url"
    $url
}
