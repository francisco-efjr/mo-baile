# Mo baile no Windows

App nativo em WinUI 3 com o mesmo motor do Mac. A decisão e as alternativas
estão no [ADR 0009](adr/0009-app-windows-winui.md).

## O que já funciona

| Área | No Windows |
|---|---|
| Início | Aparelhos (Android e iPhone por cabo), pendências do ambiente, recentes e novidades |
| Tela do aparelho | Só a tela do aparelho, grande: liga sozinha ao abrir e para ao sair (e ao fechar o app). No topo, **Android / iPhone** e a lista de aparelhos desse sistema (com **Atualizar**); escolher troca o aparelho da sessão, o mesmo do Início. Sistema sem aparelho mostra "Nenhum iPhone/Android conectado". **Android:** a janela do scrcpy (60 fps, até 1920 px) fica presa dentro da página, acompanha redimensionar, DPI e tela cheia; **Controlar com o mouse** religa o scrcpy com toque. Sem scrcpy (procura em `tools\android\scrcpy`), cai para capturas e avisa "scrcpy não encontrado; usando capturas". **iPhone:** escolha **Pelo cabo** (stream do motor, sem WebDriverAgent; sem ele, capturas com aviso) ou **Sem fio (AirPlay)**. No sem fio, o motor sobe o receptor AirPlay "Mo baile" (UxPlay, em `tools\airplay\uxplay`), sem código (desde a 3.33.1: o iOS 27 recusa a prova do PIN do UxPlay 1.73.7). O padrão é **a mesma rede do PC**: o painel diz "Conecte o iPhone ao Wi-Fi <rede>" (PC no cabo: "o Wi-Fi da rede do seu roteador"). O QR é dessa rede, com a senha do perfil salvo no Windows (`netsh wlan export profile ... key=clear` numa pasta temporária apagada na hora; a senha não vai para log); fica escondido até **Mostrar o QR da rede**, porque a tela pode estar sendo compartilhada. Rede aberta vira QR sem senha; sem senha legível, só o texto. Plano B: **Sem Wi-Fi em comum? Usar o hotspot do PC** liga o hotspot do Windows com o nome e a senha já configurados (não altera nada; desliga ao sair só se foi o Mo baile que ligou) e avisa "Pelo hotspot a imagem pode travar: a placa Wi-Fi do PC divide o rádio" (no teste, 6 a 14 s de travada pelo hotspot; liso no Wi-Fi de 5 GHz da casa). No sem fio a tela não usa o stream do cabo (`stream.start`). Quando o iPhone conecta, o painel sai e aparece "esperando a imagem"; com o vídeo, a janela do receptor fica presa na página como a do scrcpy, e a barra mostra "AirPlay · nome do iPhone". **Montar o guia com o meu iPhone** (precisa do iPhone pelo cabo) captura duas telas do próprio iPhone (Central de Controle e a lista do Espelhar Tela; guia antigo de três passos usa só os dois primeiros) e marca onde tocar; o guia fica em `%LOCALAPPDATA%\Mo baile\guia-airplay` e vira um carrossel com anel pulsando no ponto de toque (sem animação quando "Efeitos de animação" está desligado). Falhas aparecem com o texto do motor |
| Espelho e hierarquia | Espelho ao vivo, toque e digitação no aparelho, inspeção de elemento e lista filtrável. No iPhone, **Ligar espelho** primeiro confere o WebDriverAgent e, se ele não estiver de pé, liga (pode levar minutos, com o andamento à vista e **Cancelar**); o erro do motor aparece como veio, e um aviso mostra quantos dias faltam para a assinatura do WDA vencer |
| Analytics | Escuta ao vivo do Firebase Analytics: logcat no Android, log do aparelho no iPhone por cabo |
| Rede do iPhone | Só aparece com um iPhone escolhido. **Capturar** e **Parar**, filtro opcional pelo nome do processo do app; a cada 2 s, conexões (destino, porta, tipo, processo, bytes enviados e recebidos, pacotes, última vez vista) e nomes de DNS. Mostra destino, nome e tamanho do tráfego; o conteúdo HTTPS fica cifrado |
| Relatório | Spec + log (arquivo ou escuta) → auditoria → HTML, Markdown, TSV e board |
| Ambiente | O que está instalado, o próximo passo e o comando do `instalar-windows.ps1` para cada item (inclusive o serviço da Apple) |
| Ajuda | Os mesmos guias de `docs/ajuda`, com os atalhos do Windows |

Ainda não estão no Windows: o **simulador iOS**, que depende do Xcode e só
existe no Mac (o iPhone físico por cabo funciona), e **Rede HTTP, Page
Objects, Flows e Execução**, que entram nas próximas rodadas.

## Requisitos

- Windows 10 2004 (19041) ou mais novo, x64 ou ARM64. No Windows 11 o fundo é
  Mica.
- Para Android:
  - **adb**: `winget install Google.PlatformTools`;
  - **scrcpy** (opcional): `winget install Genymobile.scrcpy`;
  - o driver USB do fabricante, para aparelho físico.
- Para iPhone (por cabo, de graça):
  - o **suporte a iPhone da Apple** (Apple Mobile Device Service), que o
    Mo baile não distribui: instale pelo botão da tela Ambiente ou com
    `instalar-windows.ps1 ios` (veja abaixo).

Não precisa instalar Python nem .NET: os dois vão dentro do pacote. O pacote
também já traz o que o iPhone precisa e é de graça: o **pymobiledevice3**
(no Python embutido), o **go-ios** e o **WebDriverAgent** pré-compilado, sem
assinatura (em `tools\ios`). Licenças em `THIRD_PARTY_NOTICES.md`.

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

## iPhone por cabo

O simulador iOS só existe no Mac. No Windows, o iPhone físico funciona pelo
cabo, sem Mac e sem custo:

1. **Serviço da Apple.** Na tela **Ambiente**, no item *Suporte a iPhone da
   Apple*, use **Copiar comando de instalação** e rode no PowerShell. É o
   mesmo que:

   ```powershell
   powershell -ExecutionPolicy Bypass -File "tools\setup\instalar-windows.ps1" ios
   ```

   O alvo `ios` roda `winget install --id Apple.AppleMobileDeviceSupport -e`
   (pula se o serviço já existe; o Windows pede administrador uma vez) e, num
   clone do código, instala o pymobiledevice3 no Python do Mo baile. O iTunes
   também traz o serviço.
2. **Confiar.** Conecte o iPhone pelo cabo, desbloqueie e toque em
   **Confiar** neste computador.
3. **Analytics e Rede** já funcionam aqui (escolha o iPhone no Início e use
   as telas **Analytics** e **Rede do iPhone**): não precisam de Modo de
   desenvolvedor nem de administrador.
4. **Espelho e toque** precisam do WebDriverAgent no iPhone:
   - ligue o **Modo de desenvolvedor** em *Ajustes › Privacidade e Segurança*
     (o iPhone reinicia);
   - assine o `tools\ios\WebDriverAgentRunner-Runner.zip` com o seu **Apple
     ID grátis** (no Impactor, de código aberto, ou no Sideloadly) e instale no iPhone;
   - em *Ajustes › Geral › VPN e Gerenciamento de Dispositivo*, confie no seu
     Apple ID.

   A assinatura com Apple ID grátis **vence em 7 dias**: depois disso, assine
   e instale de novo. O Mo baile avisa antes de vencer.

   Depois disso, **Ligar espelho** na tela Espelho liga o WebDriverAgent
   sozinho (a primeira vez pode levar minutos).

No pacote **arm64**, o pymobiledevice3 vai sem `lzfse` e `pylzss` (não há
wheel para ARM64), então montar a imagem de desenvolvedor e lançar o
WebDriverAgent por ele não funcionam; Analytics e Rede funcionam. O x64 vai
completo.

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
- o go-ios e o WebDriverAgent em `tools\ios` batem com o SHA-256 de
  `tools/windows/ios-tools.json`;
- o Python embutido responde ao `engine.hello` e roda o pymobiledevice3 na
  versão fixada.

**Regra do motor:** nada de API de um sistema só. Use `mobaile.compat`, e veja
os testes em `engine/tests/unit/test_compat.py`.
