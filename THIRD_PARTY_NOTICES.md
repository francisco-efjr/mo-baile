# Avisos de terceiros

O Mo baile é distribuído sob a licença do arquivo `LICENSE`. O pacote do
Windows (`MoBaile-<versão>-windows-<arq>.zip`) leva junto os programas abaixo,
cada um sob a própria licença. Nenhum deles é modificado pelo Mo baile.

## Python embutido

- **CPython** (python.org, embeddable package), Python Software Foundation
  License. Texto em `engine\python\LICENSE.txt` no pacote.
- Os pacotes de `tools/windows/requirements-embed.txt` ficam em
  `engine\python\Lib\site-packages`, cada um com a licença no próprio
  `*.dist-info`.

## iPhone por cabo (ADR 0010)

### pymobiledevice3

- Licença: **GPL-3.0-or-later** (GNU General Public License, versão 3 ou posterior).
- Versão: 11.72.0, em `engine\python\Lib\site-packages\pymobiledevice3`.
- Código-fonte: <https://github.com/doronz88/pymobiledevice3> (tag `v11.72.0`)
  e o sdist em <https://pypi.org/project/pymobiledevice3/11.72.0/>.
- O processo do motor não carrega o pymobiledevice3: ele roda em **processos
  à parte** (`python -m pymobiledevice3 ...` e os leitores filhos de log e
  pcap do iPhone), e o motor só lê a saída deles. O pacote o distribui sem
  modificação, junto com este aviso e o link para o código-fonte
  correspondente; a licença completa vai no `*.dist-info` dele.

### go-ios

- Licença: **MIT**. Copyright (c) 2019 danielpaulus.
- Versão: 1.3.2, asset `go-ios-win.zip` da release
  <https://github.com/danielpaulus/go-ios/releases/tag/v1.3.2>, conferido pelo
  SHA-256 de `tools/windows/ios-tools.json`. Fica em `tools\ios\go-ios\ios.exe`.
- Código-fonte: <https://github.com/danielpaulus/go-ios>.

### WebDriverAgent

- Licença: **BSD-3-Clause**. Copyright (c) 2015-present, Facebook, Inc.;
  mantido pelo projeto Appium.
- Versão: 16.15.3, asset `WebDriverAgentRunner-Runner.zip` (o runner
  pré-compilado para aparelho físico, sem assinatura) da release
  <https://github.com/appium/WebDriverAgent/releases/tag/v16.15.3>, conferido
  pelo SHA-256 de `tools/windows/ios-tools.json`. Fica em
  `tools\ios\WebDriverAgentRunner-Runner.zip`.
- Código-fonte e licença: <https://github.com/appium/WebDriverAgent>
  (`LICENSE`).

## Android: Tela do aparelho (3.32.0)

### scrcpy

- Licença: **Apache-2.0**. Copyright (C) 2018 Genymobile; Copyright (C)
  2018-2026 Romain Vimont.
- Versão: 5.0.1, assets `scrcpy-win64-v5.0.1.zip` (x64) e
  `scrcpy-winarm64-v5.0.1.zip` (arm64) da release
  <https://github.com/Genymobile/scrcpy/releases/tag/v5.0.1>, conferidos pelo
  SHA-256 de `tools/windows/android-tools.json`. Ficam em
  `tools\android\scrcpy\`, sem modificação e com o `LICENSE.txt` original. O
  zip traz junto o adb e as bibliotecas que o scrcpy usa (SDL3, FFmpeg,
  libusb), cada uma com a licença dela.
- Roda como programa à parte: o motor só o lança e lê a saída dele.
- Código-fonte: <https://github.com/Genymobile/scrcpy>.

## Logs do aparelho (3.34.0)

### unifiedlog_iterator (macos-UnifiedLogs)

- Licença: **Apache-2.0**. Copyright Mandiant (Google).
- Versão: 0.7.0, asset `unifiedlog_iterator-v0.7.0-x86_64-pc-windows-msvc.zip`
  da release <https://github.com/mandiant/macos-UnifiedLogs/releases/tag/v0.7.0>,
  conferido pelo SHA-256 de `tools/windows/ios-tools.json`. Fica em
  `tools\ios\unifiedlog\`, sem modificação e com o `LICENSE` original.
- Converte o arquivo de log do iPhone (`.logarchive`) em JSONL no Windows.
  Roda como programa à parte: o motor só o lança e lê o arquivo gerado.
- Código-fonte: <https://github.com/mandiant/macos-UnifiedLogs>.

## iPhone sem cabo: receptor AirPlay (3.33.0)

### UxPlay

- Licença: **GPL-3.0**. Copyright dos autores do UxPlay (FDH2/UxPlay) e do
  RPiPlay, de onde ele vem.
- Versão e origem: compilado a partir do código-fonte da tag fixada em
  `tools/windows/airplay-tools.json` por `tools/windows/build_uxplay.sh`
  (MSYS2 UCRT64). O pacote leva `SOURCE.txt` com a tag, o commit e as versões
  dos pacotes do MSYS2, e o `LICENSE` original. As bibliotecas que vão junto
  (GStreamer, FFmpeg, GLib, libplist, OpenSSL e outras) seguem cada uma a sua
  licença (LGPL, Apache, MIT).
- Roda como programa à parte: o motor só o lança, lê a saída e o encerra.
  Nenhum código do UxPlay é importado no Mo baile (MIT).
- Não é um receptor aprovado pela Apple (não tem o chip MFi): funciona por
  engenharia reversa do protocolo.
- O anúncio no Bonjour usa o serviço Bonjour da Apple instalado no Windows,
  que não vai no pacote.
- Código-fonte: <https://github.com/FDH2/UxPlay>.

### QRCoder

- Licença: **MIT**. Copyright (c) 2013-2018 Raffael Herrmann e
  colaboradores.
- Versão: 1.6.0, pacote NuGet `QRCoder`, usado pelo `MoBaile.Core` para gerar
  o QR da rede Wi-Fi no painel do iPhone sem fio (só a matriz de módulos; o
  desenho é do app).
- Código-fonte: <https://github.com/codebude/QRCoder>.

## O que não vai no pacote

- **Apple Mobile Device Support** (o serviço que faz o Windows enxergar o
  iPhone) **não** é distribuído pelo Mo baile. Ele é baixado da Apple pelo
  winget (`winget install --id Apple.AppleMobileDeviceSupport -e`), pelo botão
  da tela Ambiente ou por `tools\setup\instalar-windows.ps1 ios`, sob os termos
  da Apple, que o próprio winget mostra.
- wintun e UxPlay não vão no pacote.
