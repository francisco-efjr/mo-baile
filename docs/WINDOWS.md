# Mo baile no Windows

App nativo em WinUI 3 com o mesmo motor do Mac. A decisão e as alternativas
estão no [ADR 0009](adr/0009-app-windows-winui.md).

## O que já funciona

| Área | No Windows |
|---|---|
| Início | Aparelhos (Android e iPhone por cabo), pendências do ambiente, recentes (com tipo e data; a spec reabre no Relatório; o que sumiu sai da lista) e novidades; cartão do aparelho em uso com atalhos; **Iniciar emulador** num AVD desligado e **Abrir emulador** (`emulators.boot`, com o andamento) |
| Tela do aparelho | Só a tela do aparelho, grande: liga sozinha ao abrir e para ao sair (e ao fechar o app). No topo, **Android / iPhone** e a lista de aparelhos desse sistema (com **Atualizar**); escolher troca o aparelho da sessão, o mesmo do Início. Sistema sem aparelho mostra "Nenhum iPhone/Android conectado". **Android:** a janela do scrcpy (60 fps, até 1920 px) fica presa dentro da página, acompanha redimensionar, DPI e tela cheia; **Controlar com o mouse** religa o scrcpy com toque. Sem scrcpy (procura em `tools\android\scrcpy`), cai para capturas e avisa "scrcpy não encontrado; usando capturas". **iPhone:** escolha **Pelo cabo** (stream do motor, sem WebDriverAgent; sem ele, capturas com aviso) ou **Sem fio (AirPlay)**. No sem fio, o motor sobe o receptor AirPlay "Mo baile" (UxPlay, em `tools\airplay\uxplay`), sem código (desde a 3.33.1: o iOS 27 recusa a prova do PIN do UxPlay 1.73.7). O padrão é **a mesma rede do PC**: o painel diz "Conecte o iPhone ao Wi-Fi <rede>" (PC no cabo: "o Wi-Fi da rede do seu roteador"). O QR é dessa rede, com a senha do perfil salvo no Windows (`netsh wlan export profile ... key=clear` numa pasta temporária apagada na hora; a senha não vai para log); fica escondido até **Mostrar o QR da rede**, porque a tela pode estar sendo compartilhada. Rede aberta vira QR sem senha; sem senha legível, só o texto. Plano B: **Sem Wi-Fi em comum? Usar o hotspot do PC** liga o hotspot do Windows com o nome e a senha já configurados (não altera nada; desliga ao sair só se foi o Mo baile que ligou) e avisa "Pelo hotspot a imagem pode travar: a placa Wi-Fi do PC divide o rádio" (no teste, 6 a 14 s de travada pelo hotspot; liso no Wi-Fi de 5 GHz da casa). No sem fio a tela não usa o stream do cabo (`stream.start`). Quando o iPhone conecta, o painel sai e aparece "esperando a imagem"; com o vídeo, a janela do receptor fica presa na página como a do scrcpy, e a barra mostra "AirPlay · nome do iPhone". **Montar o guia com o meu iPhone** (precisa do iPhone pelo cabo) captura duas telas do próprio iPhone (Central de Controle e a lista do Espelhar Tela; guia antigo de três passos usa só os dois primeiros) e marca onde tocar; o guia fica em `%LOCALAPPDATA%\Mo baile\guia-airplay` e vira um carrossel com anel pulsando no ponto de toque (sem animação quando "Efeitos de animação" está desligado). Falhas aparecem com o texto do motor |
| Logs do aparelho | Syslog do iPhone por cabo (os_trace; go-ios de reserva) e logcat do Android, ao vivo. **Iniciar/Parar**, filtro no motor (nível mínimo, processo ou PID, texto ou expressão regular `.*`, subsistema/tag, esconder), lista virtualizada até 100 mil registros, **Seguir** (rolar para cima pausa e mostra "N novos ↓"), detalhes com **Copiar**, **Salvar** em .log ou .jsonl e **Abrir arquivo…** (.jsonl). Aba **Falhas**: relatórios do aparelho, prévia e **Baixar selecionadas**. Aba **Coletar**: no iPhone, o arquivo de log dos últimos N minutos (o mesmo do `log collect` no Mac), com **Abrir na lista** quando o motor converte; no Android, o bug report completo. Sair da página não para a captura (ponto verde no menu); fechar o app para. Ctrl+F filtra, Ctrl+S salva |
| Espelho e hierarquia | Espelho ao vivo, toque e digitação no aparelho, inspeção de elemento e lista filtrável. No iPhone, **Ligar espelho** primeiro confere o WebDriverAgent e, se ele não estiver de pé, liga (pode levar minutos, com o andamento à vista e **Cancelar**); o erro do motor aparece como veio, e um aviso mostra quantos dias faltam para a assinatura do WDA vencer Painel **Atributos** do elemento escolhido (type, name, label, bounds, center, clickable) com **Copiar XPath / Copiar localizador / Copiar tudo**, o **Seletor** (Auto, ID, XPath, Coordenadas) e **Gravar como passo** (`codegen.record` no centro do elemento e depois o toque), que mostra o passo gravado e manda o código para Page Objects. **Gravar tela** (Android: `screenrecord`, cronômetro, limite de 3 min; o vídeo vai para `Documentos\Mo baile\Gravações`) e **Escutar toques** (Android: cada toque feito direto no aparelho vira passo; o clique na janela do scrcpy não entra). No iPhone as duas dizem por que não existem no Windows |
| Page Objects | Árvore **Projeto** (`pages`, `locators`, `flows` em `Documentos\Mo baile`) e editores de Python com realce no estilo do PyCharm (palavras-chave, strings, comentários, números, funções, decoradores; refeito numa pausa da digitação sem mexer no cursor). Aba fixa do Page Object da sessão: `pages/<chave>.py` e `locators/<chave>.py` **lado a lado** ou um de cada vez, alimentados pelo Gravar como passo; **Salvar** (`codegen.save`, pergunta antes de substituir arquivos que já estão no disco), **Estrutura…** (passos em ordem, **Copiar resumo**), copiar e **Limpar**. Arquivos da árvore abrem em abas, gravam com o separador e o BOM originais e, se outro programa mudou o arquivo, oferecem **Recarregar do disco** ou **Sobrescrever**. Ctrl+S salva a aba ativa; fechar aba suja pergunta, e fechar o app com algo não salvo oferece **Salvar e fechar** |
| Analytics | Escuta ao vivo do Firebase Analytics: logcat no Android, log do aparelho no iPhone por cabo; origem (automático, Android da sessão ou iPhone por cabo, sem simulador), filtro, Copiar TSV e Exportar JSON (`log_obtido.json`) |
| Rede do iPhone | Só aparece com um iPhone escolhido. **Capturar** e **Parar**, filtro opcional pelo nome do processo do app; a cada 2 s, conexões (destino, porta, tipo, processo, bytes enviados e recebidos, pacotes, última vez vista) e nomes de DNS. Mostra destino, nome e tamanho do tráfego; o conteúdo HTTPS fica cifrado |
| Rede HTTP | Requisições HTTP do app, ao vivo, numa tabela (método, status, host, caminho, tamanho, tempo; a mais nova em cima). **Configurar proxy** liga o proxy do motor e a rota reversa do adb: **só Android** (túnel CONNECT, HTTPS sem abrir). Com iPhone o botão fica desligado e a tela explica: o proxy do PC escuta em 127.0.0.1 e o iPhone não chega nele (para destino e tamanho, **Abrir Rede do iPhone**). **App em debug** / **iPhone em debug** lê o app em debug sem proxy nem certificado: OkHttp pelo logcat no Android, `CFNETWORK_DIAGNOSTICS=3` pelo cabo no iPhone. Escopo Todos · API · Mídia · Erros · Lentas, busca com `status:4xx metodo:POST host: tipo:json` (Ctrl+F), detalhe Request e Response (Headers e Body, JSON indentado sem mexer nos valores, túnel HTTPS com estado próprio), **Copiar URL**, **Copiar como cURL** (Ctrl+Shift+C, também no menu do botão direito), **Exportar HAR…** 1.2 (Ctrl+S), **Limpar** com confirmação e **Por que não vejo tráfego?** com as causas do motor |
| Execução de fluxos | Os passos gravados no motor (estrutura: #, ação, elemento, estratégia, coordenadas/seletor; texto digitado sempre mascarado), **Rodar** (F5; Android pelo localizador, com **Abrir o app do zero antes** opcional; iPhone por coordenada pelo WebDriverAgent), **Rodar flow do Maestro…** (.yaml), **Interromper** (Shift+F5; parar não conta como falha), andamento passo a passo com o passo atual destacado, saída do runner ao vivo com **Copiar log**, resumo "aprovados · falhas · tempo", **Exportar flow do Maestro** (Documentos\Mo baile\flows, diz as variáveis que o flow pede) e **Copiar resumo** |
| Execução | O projeto de automação (behave) do dono: **Abrir projeto…** (Ctrl+O, escolhe a pasta com o `main.py`; o Mo baile só lê), recentes e **Esquecer** (a pasta não é tocada). O `main` resumido: entrada, interpretador (detectado da run configuration, do SDK do PyCharm ou do `.venv\Scripts\python.exe`; **Usar** um Python desta máquina, **Escolher python.exe…** ou **Voltar à detecção**), configs com o hub (Local, Nuvem bloqueada, Não confirmado), suítes e problemas. **Doctor** com o progresso de cada checagem e **Verificar de novo**. **Rodar** (F5) pede confiança explícita antes da primeira vez, mostrando interpretador, arquivo de entrada e pasta de trabalho (o código do projeto roda nesta máquina, com as suas permissões); hub não confirmado pede **Rodar mesmo assim**. **Gravar vídeo** (Android; execução no iPhone sai sem vídeo e a tela avisa), aparelho automático ou o do app, **Parar** (Shift+F5), tempo decorrido, console ao vivo (últimas 5.000 linhas, cores de falha e de resumo, **Copiar**) e o resumo do fim (passou, falhou, indeterminado, cancelado; contagens de features, cenários e steps; **Abrir pasta da execução** e **Abrir vídeo**) |
| Relatório | Spec + log (arquivo ou escuta) → auditoria → HTML, Markdown, TSV e board; clicar num resultado abre o card para corrigir; aba Editar spec (todos os cards, regras dos valores, só os alterados são gravados); Exportar checklist; Importar prints (o OCR é o do Windows, no app; precisa de um idioma com reconhecimento de texto em Configurações > Hora e idioma > Idioma e região) |
| Ambiente | O que está instalado, o próximo passo e o comando do `instalar-windows.ps1` para cada item (inclusive o serviço da Apple) |
| Ajuda | Os mesmos guias de `docs/ajuda`, com os atalhos do Windows |
| Ajustes | Tema (Sistema, Claro, Escuro), **Reduzir animações** (corta o movimento mesmo com os efeitos de animação do Windows ligados), padrões das telas (abrir o app antes do fluxo, gravar vídeo da execução), desempenho (Automático, Completo, Equilibrado, Leve, pelo motor), motor e ferramentas (versão, Python, adb, scrcpy, WebDriverAgent e proxy), pastas com **Abrir**, **Copiar diagnóstico** (sem telemetria, mascarado) e **Restaurar padrões**. Ficam em `%LOCALAPPDATA%\Mo baile\settings.json`. Atalho Ctrl+, |
| Paleta de comandos | Ctrl+K ou Ctrl+Shift+P: busca aproximada (sem acento) nas telas e nas ações principais (espelho, logs, analytics, proxy, HAR, fluxos, execução, relatório, tema, Ajustes, relato); recentes primeiro, ação indisponível aparece apagada; ↑/↓, Enter, Esc |
| Relatar problema | Janela com título, área, o que aconteceu, o que fiz e o que esperava; marca versão, aparelho, fim dos logs do motor e do app (e-mails, tokens, senhas, JWT e CPF mascarados) e a captura da janela. Salva um .zip em `Documentos\Mo baile\Relatos` e abre a pasta. Nada é enviado pela rede |

Ainda não estão no Windows: o **simulador iOS**, que depende do Xcode e só
existe no Mac (o iPhone físico por cabo funciona), e **Page Objects e a
edição de Flows**, que entram nas próximas rodadas. Gravar passos ainda é do
Mac (ou da escuta passiva): no Windows, a Execução de fluxos roda o que o motor
tem gravado e flows do Maestro.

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
| Ajustes do app | `%LOCALAPPDATA%\Mo baile\settings.json` |
| Relatos de problema | `Documentos\Mo baile\Relatos` |

## Atalhos

| Atalho | Abre |
|---|---|
| Ctrl+0 | Início |
| Ctrl+1 | Espelho e hierarquia |
| Ctrl+2 | Analytics |
| Ctrl+3 | Relatório |
| Ctrl+4 | Ambiente |
| F1 | Ajuda |
| Ctrl+K ou Ctrl+Shift+P | Paleta de comandos |
| Ctrl+, | Ajustes |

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
