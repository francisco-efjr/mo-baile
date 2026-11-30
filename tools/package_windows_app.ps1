<#
.SYNOPSIS
  Empacota o Mo baile para Windows: app WinUI 3 + motor + Python embutido.

.DESCRIPTION
  O equivalente do tools/package_macos_app.sh (ADR 0009). Passos:

    1. dotnet test do MoBaile.Core (contrato, cliente, view models e o motor
       real). Teste falhando aborta: o pacote não sai.
    2. dotnet publish do app, self-contained (.NET e Windows App SDK dentro).
    3. Python embutido oficial (python.org), conferido pelo SHA-256 fixo
       abaixo, com o sys.path fechado no ._pth.
    4. Pillow e requests nas versões de tools/windows/requirements-embed.txt.
    5. Motor (engine/src/mobaile), CHANGELOG, LICENSE, guias e o
       instalar-windows.ps1.
    6. tools/windows/verify_windows_app.py: versão, motor idêntico e
       handshake. Sem o OK dele, nada de zip.
    7. dist/MoBaile-<versão>-windows-<arq>.zip e o .sha256.

  Rode no Windows, na raiz do repositório:

    powershell -ExecutionPolicy Bypass -File tools\package_windows_app.ps1

.PARAMETER Arch
  x64 (padrão) ou arm64.

.PARAMETER SkipTests
  Só para depurar o empacotamento. O CI nunca passa isto.
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64')]
    [string]$Arch = 'x64',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$ProgressPreference = 'SilentlyContinue'

# Python embutido: versão e SHA-256 publicados pelo python.org.
$PythonVersion = '3.13.17'
$PythonSha256 = @{
    'x64'   = '9e35319bffedab8b36ad44d8f377cb4f1733bcec257a0b6d04d94f01486ddb38'
    'arm64' = '7b58787a047b400edbfcb539aa3cdb4e2ed77bf0f22cae42b7c01cedd7dd6614'
}
$PythonArch = @{ 'x64' = 'amd64'; 'arm64' = 'arm64' }[$Arch]
$PipPlatform = @{ 'x64' = 'win_amd64'; 'arm64' = 'win_arm64' }[$Arch]

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Version = (Get-Content (Join-Path $Root 'VERSION') -Raw).Trim()
$Name = "MoBaile-$Version-windows-$Arch"
$Dist = Join-Path $Root 'dist'
$Out = Join-Path $Dist $Name
$Cache = Join-Path $Dist '.cache'
$WinApp = Join-Path $Root 'apps\MoBaileWin'

function Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }
function Run([string]$exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe $($arguments -join ' ') saiu com $LASTEXITCODE" }
}

Step "Mo baile $Version para Windows ($Arch)"
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
New-Item -ItemType Directory -Force -Path $Out, $Cache | Out-Null

if (-not $SkipTests) {
    Step 'Testes do MoBaile.Core (portão: falhou, não empacota)'
    Run dotnet @('test', (Join-Path $WinApp 'tests\MoBaile.Core.Tests'), '-c', 'Release', '--nologo')
}

Step 'Publicando o app WinUI 3 (self-contained)'
Run dotnet @('publish', (Join-Path $WinApp 'src\MoBaile.App\MoBaile.App.csproj'),
    '-c', 'Release', '-r', "win-$Arch", "-p:Platform=$Arch", '--self-contained', 'true', '-o', $Out, '--nologo')

Step "Python embutido $PythonVersion"
$zipName = "python-$PythonVersion-embed-$PythonArch.zip"
$zipPath = Join-Path $Cache $zipName
if (-not (Test-Path $zipPath)) {
    Invoke-WebRequest -Uri "https://www.python.org/ftp/python/$PythonVersion/$zipName" -OutFile $zipPath -UseBasicParsing
}
$hash = (Get-FileHash -Algorithm SHA256 $zipPath).Hash.ToLowerInvariant()
if ($hash -ne $PythonSha256[$Arch]) {
    Remove-Item $zipPath -Force
    throw "SHA-256 do $zipName não confere: $hash (esperado $($PythonSha256[$Arch]))"
}
$pyDir = Join-Path $Out 'engine\python'
Expand-Archive -Path $zipPath -DestinationPath $pyDir -Force

# O ._pth fecha o sys.path: a biblioteca, os pacotes do app e o motor. Nada de
# PYTHONPATH nem site-packages do usuário (o app também passa -s).
$tag = ($PythonVersion -split '\.')[0..1] -join ''
$pth = Join-Path $pyDir "python$tag._pth"
@("python$tag.zip", '.', 'Lib\site-packages', '..\src') | Set-Content -Path $pth -Encoding ascii

Step 'Pacotes do motor (Pillow, requests)'
$site = Join-Path $pyDir 'Lib\site-packages'
New-Item -ItemType Directory -Force -Path $site | Out-Null
Run python @('-m', 'pip', 'install', '--disable-pip-version-check', '--no-input', '--no-compile',
    '--only-binary=:all:', '--platform', $PipPlatform, '--python-version', $tag, '--implementation', 'cp',
    '--target', $site, '-r', (Join-Path $Root 'tools\windows\requirements-embed.txt'))

Step 'Motor, guias e scripts'
$src = Join-Path $Out 'engine\src'
New-Item -ItemType Directory -Force -Path $src | Out-Null
Copy-Item -Recurse (Join-Path $Root 'engine\src\mobaile') $src
Get-ChildItem -Path $src -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force
# home.summary lê as novidades do CHANGELOG ao lado do motor (parents[4] do home.py).
Copy-Item (Join-Path $Root 'CHANGELOG.md') $Out
Copy-Item (Join-Path $Root 'LICENSE') (Join-Path $Out 'LICENSE.txt')
New-Item -ItemType Directory -Force -Path (Join-Path $Out 'tools\setup') | Out-Null
Copy-Item (Join-Path $Root 'tools\setup\instalar-windows.ps1') (Join-Path $Out 'tools\setup')

Step 'Conferindo o pacote (verify-windows)'
$verifyArgs = @((Join-Path $Root 'tools\windows\verify_windows_app.py'), $Out)
if ($Arch -eq 'arm64' -and $env:PROCESSOR_ARCHITECTURE -ne 'ARM64') { $verifyArgs += '--skip-handshake' }
Run python $verifyArgs

Step 'Compactando'
$zipOut = Join-Path $Dist "$Name.zip"
if (Test-Path $zipOut) { Remove-Item $zipOut -Force }
Compress-Archive -Path $Out -DestinationPath $zipOut -CompressionLevel Optimal
$sum = (Get-FileHash -Algorithm SHA256 $zipOut).Hash.ToLowerInvariant()
"$sum  $Name.zip" | Set-Content -Path "$zipOut.sha256" -Encoding ascii
Write-Host "Pronto: $zipOut"
Write-Host "SHA-256: $sum"
