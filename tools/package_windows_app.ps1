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
    4. Pacotes do motor e o pymobiledevice3 (iPhone por cabo), nas versões
       fixas de tools/windows/requirements-embed.txt.
    5. Ferramentas do iPhone (go-ios e o WebDriverAgent pré-compilado), de
       tools/windows/ios-tools.json, cada uma conferida pelo SHA-256, em
       tools\ios. O serviço da Apple não vai junto: o usuário instala pelo
       winget (botão do Ambiente ou instalar-windows.ps1 ios).
    6. Motor (engine/src/mobaile), CHANGELOG, LICENSE, THIRD_PARTY_NOTICES,
       guias e o instalar-windows.ps1.
    7. tools/windows/verify_windows_app.py: versão, motor idêntico,
       ferramentas do iPhone e handshake. Sem o OK dele, nada de zip.
    8. dist/MoBaile-<versão>-windows-<arq>.zip e o .sha256.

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
    [switch]$SkipTests,
    # Zip do UxPlay feito por tools\windows\build_uxplay.ps1 (padrão: build\uxplay\uxplay-win-<arch>.zip).
    [string]$AirPlayZip,
    [switch]$SkipAirPlay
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
# win32 e win32\lib são os módulos do pywin32 (o pymobiledevice3 usa no
# Windows), que o pywin32.pth poria no sys.path se o ._pth deixasse o site rodar.
@("python$tag.zip", '.', 'Lib\site-packages', 'Lib\site-packages\win32', 'Lib\site-packages\win32\lib', '..\src') |
    Set-Content -Path $pth -Encoding ascii

Step 'Pacotes do motor e pymobiledevice3'
$site = Join-Path $pyDir 'Lib\site-packages'
New-Item -ItemType Directory -Force -Path $site | Out-Null
$requirements = Join-Path $Root 'tools\windows\requirements-embed.txt'
$pipExtra = @()
if ($Arch -eq 'arm64') {
    # lzfse e pylzss não publicam wheel win_arm64. O arquivo é um freeze
    # completo, então --no-deps instala o resto exatamente como fixado.
    $requirements = Join-Path $Cache 'requirements-embed-arm64.txt'
    Get-Content (Join-Path $Root 'tools\windows\requirements-embed.txt') -Encoding utf8 |
        Where-Object { $_ -notmatch '^(lzfse|pylzss)==' } | Set-Content -Path $requirements -Encoding utf8
    $pipExtra = @('--no-deps')
}
Run python (@('-m', 'pip', 'install', '--disable-pip-version-check', '--no-input', '--no-compile',
    '--only-binary=:all:', '--platform', $PipPlatform, '--python-version', $tag, '--implementation', 'cp',
    '--target', $site, '-r', $requirements) + $pipExtra)
# As DLLs do pywin32 (pywintypes, pythoncom) ao lado do python.exe: o ._pth
# não deixa o pywin32_bootstrap rodar, e sem ele o Windows só as acha ali.
Copy-Item (Join-Path $site 'pywin32_system32\*.dll') $pyDir

Step 'Ferramentas do iPhone (tools\windows\ios-tools.json)'
$iosManifest = Get-Content (Join-Path $Root 'tools\windows\ios-tools.json') -Raw -Encoding utf8 | ConvertFrom-Json
$iosDir = Join-Path $Out $iosManifest.destino
New-Item -ItemType Directory -Force -Path $iosDir | Out-Null
foreach ($tool in $iosManifest.ferramentas) {
    $toolZip = Join-Path $Cache "$($tool.nome)-$($tool.versao)-$($tool.arquivo)"
    if (-not (Test-Path $toolZip)) {
        Invoke-WebRequest -Uri $tool.url -OutFile $toolZip -UseBasicParsing
    }
    $toolHash = (Get-FileHash -Algorithm SHA256 $toolZip).Hash.ToLowerInvariant()
    if ($toolHash -ne $tool.sha256) {
        Remove-Item $toolZip -Force
        throw "SHA-256 do $($tool.arquivo) não confere: $toolHash (esperado $($tool.sha256))"
    }
    if ($tool.extrair) {
        Expand-Archive -Path $toolZip -DestinationPath (Join-Path $iosDir $tool.extrair) -Force
    } else {
        Copy-Item $toolZip (Join-Path $iosDir $tool.arquivo)
    }
}

Step "Ferramentas do Android (tools\windows\android-tools.json, $Arch)"
$androidManifest = Get-Content (Join-Path $Root 'tools\windows\android-tools.json') -Raw -Encoding utf8 | ConvertFrom-Json
$androidDir = Join-Path $Out $androidManifest.destino
New-Item -ItemType Directory -Force -Path $androidDir | Out-Null
foreach ($tool in @($androidManifest.ferramentas | Where-Object { $_.arch -eq $Arch })) {
    $toolZip = Join-Path $Cache "$($tool.nome)-$($tool.versao)-$($tool.arquivo)"
    if (-not (Test-Path $toolZip)) {
        Invoke-WebRequest -Uri $tool.url -OutFile $toolZip -UseBasicParsing
    }
    $toolHash = (Get-FileHash -Algorithm SHA256 $toolZip).Hash.ToLowerInvariant()
    if ($toolHash -ne $tool.sha256) {
        Remove-Item $toolZip -Force
        throw "SHA-256 do $($tool.arquivo) não confere: $toolHash (esperado $($tool.sha256))"
    }
    $tmpExtract = Join-Path $Cache "extrair-$($tool.nome)-$($tool.arch)"
    if (Test-Path $tmpExtract) { Remove-Item $tmpExtract -Recurse -Force }
    Expand-Archive -Path $toolZip -DestinationPath $tmpExtract -Force
    $alvo = Join-Path $androidDir $tool.extrair
    if (Test-Path $alvo) { Remove-Item $alvo -Recurse -Force }
    Move-Item (Join-Path $tmpExtract $tool.subpasta) $alvo
    Remove-Item $tmpExtract -Recurse -Force
    # Atalhos de terminal do zip não servem dentro do app.
    Get-ChildItem $alvo -Include '*.bat', '*.vbs' -Recurse | Remove-Item -Force
    # Origem conferida: o verify-windows compara com o manifesto.
    @{ nome = $tool.nome; versao = $tool.versao; arch = $tool.arch; sha256 = $tool.sha256 } |
        ConvertTo-Json | Set-Content -Path (Join-Path $alvo 'origem.json') -Encoding utf8
}

Step "Receptor AirPlay (tools\windows\airplay-tools.json, $Arch)"
# iPhone sem cabo (3.33.0): o UxPlay (GPL-3.0) compilado do código-fonte fixado
# por build_uxplay.ps1. Vai em tools\airplay\uxplay e roda como programa à parte.
$airplayManifest = Get-Content (Join-Path $Root 'tools\windows\airplay-tools.json') -Raw -Encoding utf8 | ConvertFrom-Json
if ($SkipAirPlay -or ($airplayManifest.arch -notcontains $Arch)) {
    Write-Host "  AirPlay fora deste pacote ($Arch)."
} else {
    if (-not $AirPlayZip) { $AirPlayZip = Join-Path $Root ($airplayManifest.zip_padrao -replace '\{arch\}', $Arch) }
    if (-not (Test-Path $AirPlayZip)) {
        throw "Zip do UxPlay não encontrado em $AirPlayZip. Rode: pwsh tools\windows\build_uxplay.ps1 -OutZip `"$AirPlayZip`" (ou passe -SkipAirPlay)."
    }
    $airplayDir = Join-Path $Out $airplayManifest.destino
    if (Test-Path $airplayDir) { Remove-Item $airplayDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $airplayDir | Out-Null
    Expand-Archive -Path $AirPlayZip -DestinationPath $airplayDir -Force
    $uxDir = Join-Path $airplayDir 'uxplay'
    $source = Get-Content (Join-Path $uxDir 'SOURCE.txt') -Raw -Encoding utf8
    if ($source -notmatch [regex]::Escape($airplayManifest.commit)) {
        throw "O UxPlay do zip não vem do commit $($airplayManifest.commit) (SOURCE.txt)."
    }
    @{ nome = $airplayManifest.nome; versao = $airplayManifest.versao; commit = $airplayManifest.commit; arch = $Arch
       sha256_zip = (Get-FileHash -Algorithm SHA256 $AirPlayZip).Hash.ToLowerInvariant() } |
        ConvertTo-Json | Set-Content -Path (Join-Path $uxDir 'origem.json') -Encoding utf8
}

Step 'Motor, guias e scripts'
$src = Join-Path $Out 'engine\src'
New-Item -ItemType Directory -Force -Path $src | Out-Null
Copy-Item -Recurse (Join-Path $Root 'engine\src\mobaile') $src
Get-ChildItem -Path $src -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force
# home.summary lê as novidades do CHANGELOG ao lado do motor (parents[4] do home.py).
Copy-Item (Join-Path $Root 'CHANGELOG.md') $Out
Copy-Item (Join-Path $Root 'LICENSE') (Join-Path $Out 'LICENSE.txt')
Copy-Item (Join-Path $Root 'THIRD_PARTY_NOTICES.md') $Out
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
