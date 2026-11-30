# ADR 0009 — App nativo para Windows em WinUI 3

Data: 2026-11-30
Status: aceito

## Contexto

O app nativo é SwiftUI e só roda no macOS (ADR 0001, ADR 0002). Fora dele, o
ADR 0007 deu o Relatório e o logcat salvo no navegador (`python -m mobaile.web`).
O dono pediu um executável Windows com o mesmo padrão de qualidade do Mac.

O motor Python já era a fonte da verdade, mas não subia no Windows. Um
`signal.SIGKILL` no nível do módulo `project_run` derrubava o import, e havia
chamadas POSIX diretas em vários lugares: `O_NOFOLLOW`, `fchmod`, `getuid`,
`dir_fd`, `os.killpg` e `start_new_session`.

A pesquisa de 30/11 comparou quatro caminhos pelo critério desempenho mais
aparência:

| Caminho | Ponto forte | Ponto fraco |
|---|---|---|
| WinUI 3 | Fluent nativo e Mica | Só compila no Windows |
| WPF com WPF UI | Maduro | Visual imitado |
| Avalonia | Compila e testa no Mac | Tema próprio |
| WebView2 (pywebview ou Tauri) | Reaproveita o front web | Mais memória; o espelho passaria por base64 até o canvas |

O dono escolheu WinUI 3.

## Decisão

1. **O mesmo motor, o mesmo contrato.** O app Windows sobe
   `python -m mobaile.rpc` como processo filho, sem janela de console, e fala o
   JSON-RPC de [PROTOCOLO_RPC.md](../PROTOCOLO_RPC.md). Nenhum método novo foi
   criado e nenhuma regra foi duplicada em C#.
2. **`mobaile/compat.py` concentra o que muda entre sistemas.** Módulo do motor
   não testa `sys.platform` nem chama API de um sistema só: pede ao `compat`.
   No Windows, cada garantia é cumprida de outro jeito:

   | Garantia | No Windows |
   |---|---|
   | Recusar link simbólico (`O_NOFOLLOW`) | Link e junção do NTFS conferidos pelo caminho |
   | Permissão 0600/0700 | ACL do perfil, em `%LOCALAPPDATA%` |
   | Parada de grupo por sinais POSIX | CTRL_BREAK, depois `taskkill /T` e `taskkill /T /F` |
   | Escrita atômica com `dir_fd` | Conferência pelo caminho e depois `os.replace` |
   | stdio do protocolo | UTF-8 com LF em qualquer sistema |

   Logs ficam em `%LOCALAPPDATA%\Mo baile\Logs` e dados em
   `%APPDATA%\Mo baile`.
3. **Duas camadas em `apps/MoBaileWin`:**
   - **`MoBaile.Core`** (`net10.0`, sem WinUI) tem o cliente JSON-RPC, o
     localizador do motor, os DTOs, a projeção de toque e os view models
     (CommunityToolkit.Mvvm). Compila e testa em qualquer sistema, inclusive no
     Mac de quem desenvolve.
   - **`MoBaile.App`** (WinUI 3, Windows App SDK 2.6) só desenha e liga eventos.
     Compila só no Windows.
4. **O contrato é verificado dos dois lados, como no Swift.**
   `EngineContractTests` decodifica as mesmas `engine_payloads.json` que o motor
   gera (`make fixtures`). `RealEngineTests` sobe o motor de verdade pelo
   caminho do app e confere handshake, acento no stdio e o fim do processo.
5. **Pacote sem instalador nem runtime.** O app é publicado self-contained
   (.NET e Windows App SDK dentro), sem MSIX. O Python é o embeddable oficial
   3.13.17, com SHA-256 fixo e `sys.path` fechado no `._pth` (o PYTHONPATH do
   usuário não entra). Pillow e requests vão em versões fixas. O pacote é um zip
   com `MoBaile.exe` e um `.sha256`. O adb e o scrcpy não vão junto: a licença
   do SDK do Android não permite redistribuir, e o Ambiente ensina a instalar
   pelo winget.
6. **Escopo da primeira entrega (3.29.0):** Início, Espelho e Hierarquia
   Android, Analytics, Relatório, Ambiente e Ajuda. O iOS fica de fora porque
   depende do Xcode. Rede HTTP, Page Objects, Flows e Execução vêm nas próximas
   rodadas, pelos mesmos métodos do motor.

## Consequências

- **A prova no Windows é o CI.** O workflow `windows.yml` roda:
  - a suíte do motor no `windows-latest` (Python 3.12 e 3.13);
  - o `MoBaile.Core` no Windows e no Linux;
  - o empacotamento x64 e arm64 com o `verify_windows_app.py` (versão, motor
    idêntico, handshake do Python embutido);
  - a abertura do `MoBaile.exe`, conferindo que o motor sobe como filho.
- **O app instalado no Mac também muda**, porque o motor mudou. Toda tarefa
  segue terminando com `make update-native` (AGENTS.md).
- **Sem assinatura de código.** O Windows SmartScreen avisa na primeira
  abertura ("Mais informações › Executar assim mesmo"). Um certificado de
  assinatura é decisão do dono, como o Developer ID no Mac.
- **Lacunas conhecidas no Windows:**
  - `group_alive` olha só o processo principal;
  - o CTRL_BREAK do scrcpy na gravação não foi provado com aparelho;
  - a atualização dentro do app (ADR 0008) ainda não existe.
