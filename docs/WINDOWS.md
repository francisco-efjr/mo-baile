# Mo baile no Windows

App nativo em WinUI 3 com o mesmo motor do Mac. A decisão e as alternativas
estão no [ADR 0009](adr/0009-app-windows-winui.md).

## O que já funciona

| Área | No Windows |
|---|---|
| Início | Aparelhos, pendências do ambiente, recentes e novidades |
| Espelho e hierarquia | Espelho do Android ao vivo, toque e digitação no aparelho, inspeção de elemento e lista filtrável |
| Analytics | Escuta ao vivo do Firebase Analytics pelo logcat |
| Relatório | Spec + log (arquivo ou escuta) → auditoria → HTML, Markdown, TSV e board |
| Ambiente | O que está instalado, o próximo passo e o comando do `instalar-windows.ps1` |
| Ajuda | Os mesmos guias de `docs/ajuda`, com os atalhos do Windows |

Ainda não estão no Windows: **iOS**, que depende do Xcode, e **Rede HTTP,
Page Objects, Flows e Execução**, que entram nas próximas rodadas.

## Requisitos

- Windows 10 2004 (19041) ou mais novo, x64 ou ARM64. No Windows 11 o fundo é
  Mica.
- Para Android:
  - **adb**: `winget install Google.PlatformTools`;
  - **scrcpy** (opcional): `winget install Genymobile.scrcpy`;
  - o driver USB do fabricante, para aparelho físico.

Não precisa instalar Python nem .NET: os dois vão dentro do pacote.

## Instalar

1. Baixe `MoBaile-<versão>-windows-x64.zip` (ou `-arm64`). Hoje o pacote sai
   dos artefatos do workflow **Windows** do GitHub Actions.
2. Confira o SHA-256 no PowerShell e compare com o `.sha256` ao lado:

   ```powershell
   Get-FileHash .\MoBaile-3.29.0-windows-x64.zip -Algorithm SHA256
   ```

3. Descompacte numa pasta sua, por exemplo
   `%LOCALAPPDATA%\Programs\Mo baile`, e abra `MoBaile.exe`.
4. O app não é assinado. Na primeira abertura, o SmartScreen pode avisar. Use
   **Mais informações › Executar assim mesmo**.

## Onde ficam as coisas

| O quê | Onde |
|---|---|
| Log do motor | `%LOCALAPPDATA%\Mo baile\Logs\engine.log` |
| Log do app | `%LOCALAPPDATA%\Mo baile\Logs\app.log` |
| Recentes e dados do motor | `%APPDATA%\Mo baile` |
| Relatórios exportados | `Documentos\Mo baile\Relatórios` |

## Atalhos

| Atalho | Abre |
|---|---|
| Ctrl+0 | Início |
| Ctrl+1 | Espelho e hierarquia |
| Ctrl+2 | Analytics |
| Ctrl+3 | Relatório |
| Ctrl+4 | Ambiente |
| F1 | Ajuda |

No espelho:

- **clique**: toca no aparelho;
- **clique com o botão direito** (ou com **Inspecionar** ligado): só mostra o
  elemento.

## Para quem desenvolve

O app fica em `apps/MoBaileWin`:

- **`src/MoBaile.Core`**: cliente JSON-RPC, view models e projeção. Compila e
  testa em qualquer sistema.
- **`src/MoBaile.App`**: telas em WinUI 3. Compila só no Windows.
- **`tests/MoBaile.Core.Tests`**: contrato pelas fixtures do motor, motor falso,
  motor real, view models e ajuda.

```bash
make test-dotnet        # MoBaile.Core em qualquer sistema (precisa do .NET SDK)
```

No Windows, para gerar e conferir o pacote:

```powershell
powershell -ExecutionPolicy Bypass -File tools\package_windows_app.ps1
python tools\windows\verify_windows_app.py dist\MoBaile-<versão>-windows-x64
```

O empacotamento roda os testes, publica o app, baixa o Python embutido
(conferido pelo SHA-256) e só gera o zip depois do OK do
`verify_windows_app.py`. O OK prova que:

- a versão do app é a do `VERSION`;
- o motor embutido é idêntico ao `engine/src`;
- o Python embutido responde ao `engine.hello`.

**Regra do motor:** nada de API de um sistema só. Use `mobaile.compat`, e veja
os testes em `engine/tests/unit/test_compat.py`.
