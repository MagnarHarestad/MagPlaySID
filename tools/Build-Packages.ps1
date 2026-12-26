<#
.SYNOPSIS
  Builds the Windows and Linux packages of MagPlaySID on this PC, both at once.

.DESCRIPTION
  Runs packaging\magplaysid\package.sh for win-x64 and linux-x64 side by side, each with a build
  folder of its own (out\build\<system>, kept so that the next build is quicker), and writes the
  checksums of the packages into out\SHA256SUMS.txt:
    out\win-x64\MagPlaySID-<version>-windows-x64.zip
    out\linux-x64\MagPlaySID-<version>-linux-x64.tar.gz

  The builds share as many workers as the processor has threads, less two, and run at below-normal
  priority, so the computer stays usable. Needs the .NET SDK and Git for Windows (its bash). The Mac
  packages can only be made on a Mac: see tools\Release.ps1.

.EXAMPLE
  .\tools\Build-Packages.ps1                 # the version in the project file
  .\tools\Build-Packages.ps1 -Version 2.14
  .\tools\Build-Packages.ps1 -Parallel 2     # gentler, when the computer is needed for something heavy
#>
[CmdletBinding()]
param(
    [string] $Version,
    [ValidateRange(1, 64)]
    [int] $Parallel = [Math]::Max([Environment]::ProcessorCount - 2, 1)
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out = Join-Path $root 'out'
$systems = @('win-x64', 'linux-x64')

if (-not $Version) {
    $project = [System.IO.File]::ReadAllText((Join-Path $root 'src\MagPlaySID\MagPlaySID.csproj'))
    $Version = [regex]::Match($project, '<Version>([^<]+)</Version>').Groups[1].Value
}
if ($Version -notmatch '^[0-9]+\.[0-9]+(\.[0-9]+)?$') { throw "The version must be like 2.14, not '$Version'." }

# Git's own bash: the one Windows finds first may be WSL's, which sees other paths and has no .NET.
# Git says where it is installed: <Git>/mingw64/libexec/git-core.
$bash = [System.IO.Path]::GetFullPath((Join-Path (& git --exec-path) '..\..\..\bin\bash.exe'))
if (-not (Test-Path -LiteralPath $bash -PathType Leaf)) { throw "Git's bash was not found at $bash." }

# What this starts takes over its priority.
[System.Diagnostics.Process]::GetCurrentProcess().PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal
$env:WORKERS = [Math]::Max([Math]::Floor($Parallel / $systems.Count), 1)

New-Item -ItemType Directory -Force -Path $out | Out-Null
Write-Host "MagPlaySID $Version for $($systems -join ' and ')..."
$timer = [System.Diagnostics.Stopwatch]::StartNew()
$builds = foreach ($system in $systems) {
    $log = Join-Path $out "$system.log"
    $build = Start-Process -FilePath $bash -WorkingDirectory $root -PassThru -WindowStyle Hidden `
        -ArgumentList 'packaging/magplaysid/package.sh', $system, $Version `
        -RedirectStandardOutput $log -RedirectStandardError "$log.errors"
    $null = $build.Handle   # keeps the exit code readable
    [pscustomobject]@{ System = $system; Process = $build; Log = $log }
}
$failed = @()
foreach ($build in $builds) {
    $build.Process.WaitForExit()
    if ($build.Process.ExitCode -eq 0) { continue }
    $failed += $build.System
    Get-Content -LiteralPath $build.Log, "$($build.Log).errors" -Tail 40 | ForEach-Object { Write-Host $_ }
}
if ($failed) { throw "The package for $($failed -join ' and ') failed; its log is in $out." }

$packages = @(
    (Join-Path $out "win-x64\MagPlaySID-$Version-windows-x64.zip"),
    (Join-Path $out "linux-x64\MagPlaySID-$Version-linux-x64.tar.gz"))
$sums = foreach ($package in $packages) {
    if (-not (Test-Path -LiteralPath $package -PathType Leaf)) { throw "$package was not made." }
    "$((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $package -Leaf)"
}
[System.IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding $false))

foreach ($package in $packages) { Write-Host ('  {0}  {1:N1} MB' -f $package, ((Get-Item -LiteralPath $package).Length / 1MB)) }
Write-Host "Elapsed: $($timer.Elapsed.ToString('mm\:ss'))"
