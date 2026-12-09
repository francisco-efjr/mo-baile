<#
.SYNOPSIS
  Builds uxplay.exe with tools/windows/build_uxplay.sh inside MSYS2 and zips the staged folder.

.EXAMPLE
  pwsh tools/windows/build_uxplay.ps1 -OutZip dist\uxplay-win-x64.zip
  pwsh tools/windows/build_uxplay.ps1 -OutZip dist\uxplay.zip -Msys2Root D:\msys64 -InstallDeps

.NOTES
  MSYS2 lookup order: -Msys2Root, $env:MSYS2_ROOT, $env:RUNNER_TEMP\msys64 (msys2/setup-msys2),
  C:\msys64, C:\tools\msys64. The zip has a single top folder "uxplay" (see build_uxplay.sh for
  the layout and for the GST_* variables the launcher has to set).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $OutZip,
    [string] $Msys2Root,
    [ValidateSet('x64', 'arm64')] [string] $Arch = 'x64',
    [string] $WorkDir,
    [string] $StageDir,
    [switch] $InstallDeps
)
$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script = Join-Path $PSScriptRoot 'build_uxplay.sh'

$candidates = @($Msys2Root, $env:MSYS2_ROOT)
if ($env:RUNNER_TEMP) { $candidates += (Join-Path $env:RUNNER_TEMP 'msys64') }
$candidates += 'C:\msys64', 'C:\tools\msys64'
$root = $candidates | Where-Object { $_ -and (Test-Path (Join-Path $_ 'usr\bin\bash.exe')) } | Select-Object -First 1
if (-not $root) { throw "MSYS2 not found (tried: $($candidates -join ', ')). Set MSYS2_ROOT or pass -Msys2Root." }
$bash = Join-Path $root 'usr\bin\bash.exe'
Write-Host "MSYS2: $root"

if (-not $WorkDir) { $WorkDir = Join-Path $repo 'build\uxplay\work' }
if (-not $StageDir) { $StageDir = Join-Path $repo "build\uxplay\uxplay-$Arch" }
$stage = [System.IO.Path]::GetFullPath($StageDir)
New-Item -ItemType Directory -Force $WorkDir | Out-Null

$env:MSYSTEM = if ($Arch -eq 'arm64') { 'CLANGARM64' } else { 'UCRT64' }
$env:CHERE_INVOKING = '1'
$env:MSYS2_PATH_TYPE = 'minimal'
$env:WORK_DIR = $WorkDir   # MSYS2 converts Windows paths in env vars it recognises; the .sh re-resolves it

$flags = @()
if ($InstallDeps) { $flags += '--install-deps' }
# $1 = script, $2.. = flags, last = staging dir; all Windows paths are converted with cygpath.
$inner = 'export WORK_DIR="$(cygpath -u "$WORK_DIR")"; s="$(cygpath -u "$1")"; shift; ' +
         'out="$(cygpath -u "${@: -1}")"; set -- "${@:1:$#-1}"; exec bash "$s" "$@" "$out"'
Push-Location $repo
try {
    & $bash -lc $inner 'build_uxplay' $script @flags $stage
    if ($LASTEXITCODE -ne 0) { throw "build_uxplay.sh failed with exit code $LASTEXITCODE" }
} finally { Pop-Location }

if (-not (Test-Path (Join-Path $stage 'uxplay.exe'))) { throw "uxplay.exe missing in $stage" }

$OutZip = [System.IO.Path]::GetFullPath($OutZip)
New-Item -ItemType Directory -Force (Split-Path $OutZip) | Out-Null
if (Test-Path $OutZip) { Remove-Item $OutZip -Force }
# Zip with a single top folder named "uxplay".
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("uxplay-zip-" + [guid]::NewGuid())
New-Item -ItemType Directory $tmp | Out-Null
try {
    Copy-Item $stage (Join-Path $tmp 'uxplay') -Recurse
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $tmp 'uxplay'), $OutZip,
        [System.IO.Compression.CompressionLevel]::Optimal, $true)
} finally { Remove-Item $tmp -Recurse -Force }
$hash = (Get-FileHash $OutZip -Algorithm SHA256).Hash.ToLower()
Write-Host ("zip: {0} ({1:N1} MB) sha256 {2}" -f $OutZip, ((Get-Item $OutZip).Length / 1MB), $hash)
