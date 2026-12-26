<#
.SYNOPSIS
  Releases the version in the project file: Windows and Linux built on this PC, the Mac on GitHub.

.DESCRIPTION
  1. Checks: everything committed and pushed on main, no tag or release of this version yet, and the
     website (docs\index.html) with the download links of this version.
  2. Builds the Windows and Linux packages, both at once (tools\Build-Packages.ps1).
  3. Tags the commit vX.Y, pushes the tag and opens a DRAFT release with the packages and the notes.
  4. Starts the macos-release workflow on GitHub, the only thing built there, and waits for it: it
     adds the Mac packages to the draft and writes the checksums of all four anew.
  5. Looks that the draft has every package, and those built here unchanged, and publishes it.

  The app's own update and the website follow the latest published release, so it is a draft until
  the last package is in it. If the Mac build fails, the draft stays as it is: put right what was
  wrong, then go on from step 4 with -Resume.

.PARAMETER Notes
  A Markdown file saying what is new, for people using the app.

.PARAMETER DryRun
  Builds the packages only: no tag, no release, nothing on GitHub.

.PARAMETER Resume
  Goes on with this version's draft release from the Mac packages.

.EXAMPLE
  .\tools\Release.ps1 -DryRun
  .\tools\Release.ps1 -Notes notes.md
  .\tools\Release.ps1 -Resume
#>
[CmdletBinding()]
param(
    [string] $Notes,
    [switch] $DryRun,
    [switch] $Resume
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repository = 'MagnarHarestad/MagPlaySID'
$workflow = 'macos-release.yml'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out = Join-Path $root 'out'

# Runs a program and gives back what it wrote. git and gh write their progress as errors, which Windows
# PowerShell would stop at; only the exit code says whether something failed.
function Invoke-Program([string] $what, [scriptblock] $command) {
    $before = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $lines = @(& $command 2>&1 | ForEach-Object { "$_" }) }
    finally { $ErrorActionPreference = $before }
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE): $($lines -join [Environment]::NewLine)" }
    return $lines
}

$project = [System.IO.File]::ReadAllText((Join-Path $root 'src\MagPlaySID\MagPlaySID.csproj'))
$version = [regex]::Match($project, '<Version>([^<]+)</Version>').Groups[1].Value
$tag = "v$version"
$packages = @("MagPlaySID-$version-windows-x64.zip", "MagPlaySID-$version-linux-x64.tar.gz",
    "MagPlaySID-$version-macos-arm64.zip", "MagPlaySID-$version-macos-x64.zip")

if ($Notes) { $Notes = (Resolve-Path -LiteralPath $Notes).Path }
Set-Location $root
if ($DryRun) {
    & (Join-Path $PSScriptRoot 'Build-Packages.ps1') -Version $version
    Write-Host 'Dry run: no tag, no release.'
    return
}

if (-not $Resume) {
    # ---- 1. checks
    if (-not $Notes) { throw 'Say what is new in a file: -Notes notes.md' }
    if (Invoke-Program 'git status' { git status --porcelain --untracked-files=no }) { throw 'There are changes that are not committed.' }
    if ((Invoke-Program 'git rev-parse' { git rev-parse --abbrev-ref HEAD }) -ne 'main') { throw 'Releases are made from main.' }
    $null = Invoke-Program 'git fetch' { git fetch origin --tags --quiet }
    if ((Invoke-Program 'git rev-parse' { git rev-parse HEAD }) -ne (Invoke-Program 'git rev-parse' { git rev-parse origin/main })) {
        throw 'main is not the same here and on GitHub: push (or pull) first.'
    }
    if (Invoke-Program 'git tag' { git tag --list $tag }) { throw "$tag is there already: raise <Version> in the project file." }
    $site = [System.IO.File]::ReadAllText((Join-Path $root 'docs\index.html'))
    if (-not $site.Contains("releases/download/$tag/MagPlaySID-$version-")) { throw "docs\index.html does not have the download links of $version." }

    # ---- 2. the packages built here
    & (Join-Path $PSScriptRoot 'Build-Packages.ps1') -Version $version

    # ---- 3. the tag and the draft
    $files = @("win-x64\$($packages[0])", "linux-x64\$($packages[1])", 'SHA256SUMS.txt') | ForEach-Object { Join-Path $out $_ }
    $null = Invoke-Program 'git tag' { git tag $tag }
    $null = Invoke-Program 'git push' { git push origin $tag }
    $null = Invoke-Program 'gh release create' {
        gh release create $tag @files -R $repository --draft --verify-tag --title "MagPlaySID $version" --notes-file $Notes
    }
    Write-Host "Draft release $tag made, with Windows and Linux."
}

# ---- 4. the Mac packages, on GitHub
$known = @(Invoke-Program 'gh run list' { gh run list -R $repository -w $workflow -L 50 --json databaseId -q '.[].databaseId' })
$null = Invoke-Program 'gh workflow run' { gh workflow run $workflow -R $repository -f "version=$version" }
$run = $null
for ($i = 0; $i -lt 30 -and -not $run; $i++) {
    Start-Sleep -Seconds 3
    $run = Invoke-Program 'gh run list' { gh run list -R $repository -w $workflow -L 50 --json databaseId -q '.[].databaseId' } |
        Where-Object { $known -notcontains $_ } | Select-Object -First 1
}
if (-not $run) { throw 'The Mac build did not start on GitHub. Go on later with: .\tools\Release.ps1 -Resume' }
Write-Host "Building the Mac packages: https://github.com/$repository/actions/runs/$run"
try { $null = Invoke-Program 'The Mac build' { gh run watch $run -R $repository --exit-status --interval 15 } }
catch { throw "The Mac build failed; the release is still a draft. Go on with -Resume when it is put right: https://github.com/$repository/actions/runs/$run" }

# ---- 5. look it over and publish
$there = Invoke-Program 'gh release view' { gh release view $tag -R $repository --json assets -q '.assets[].name' }
$missing = @($packages + 'SHA256SUMS.txt' | Where-Object { $there -notcontains $_ })
if ($missing) { throw "The draft is without $($missing -join ', '), so it is not published." }
$sums = Invoke-Program 'gh release download' { gh release download $tag -R $repository --pattern SHA256SUMS.txt --output - }
foreach ($line in [System.IO.File]::ReadAllLines((Join-Path $out 'SHA256SUMS.txt'))) {
    if ($sums -notcontains $line) { throw "The draft's checksums do not have what was built here, so it is not published: $line" }
}
$null = Invoke-Program 'gh release edit' { gh release edit $tag -R $repository --draft=false --latest }
Write-Host "Released: https://github.com/$repository/releases/tag/$tag"
