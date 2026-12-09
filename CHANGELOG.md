# Changelog

Todas as mudanças relevantes do Mo baile ficam aqui, da mais nova para a mais
antiga. O formato segue o [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/)
e a numeração segue o [Versionamento Semântico](https://semver.org/lang/pt-BR/).
A regra de quando e como subir a versão está em [docs/VERSIONAMENTO.md](docs/VERSIONAMENTO.md).

## [3.34.2] - 2026-12-09

### Corrigido

- Ajustes do Windows: a pasta do log do motor e das preferências usa o mesmo
  leitor de caminho do resto do núcleo, e o teste passa também no Linux do CI.

## [3.34.1] - 2026-12-09

### Corrigido

- O núcleo do app do Windows lê os caminhos que vêm do motor com `\` e `/` em
  qualquer sistema (`PathText`). No Linux do CI, o nome do print saía com o
  caminho inteiro e o editor de spec montava um caminho errado.
- O CI do Windows publica cada teste C# que falhou como anotação, que dá para
  ler sem login.

## [3.34.0] - 2026-12-09

O app do Windows chega perto do Mac: as telas que faltavam vieram, e os logs
do iPhone agora saem pelo cabo, no Windows.

### Adicionado

- **Logs do aparelho (Windows e motor).** Log ao vivo do iPhone por cabo (sem o
  túnel do iOS 17+, pelo serviço os_trace do lockdown) e do Android (logcat),
  com processo, nível, subsistema e categoria. Filtros por nível, processo ou
  PID, texto, regex e subsistema; seguir e pausar; até 100 mil linhas; salvar em
  `.log` ou `.jsonl`. Se o pymobiledevice3 falhar, o motor usa o go-ios.
- **Falhas.** Lista, lê e baixa os relatórios de falha do iPhone (`crash.*`) e
  os tombstones e o buffer de crash do Android.
- **Coletar o log completo.** O `.logarchive` do iPhone (o mesmo do `log
  collect` do Mac) é coletado e convertido no Windows pelo `unifiedlog_iterator`
  da Mandiant (Apache-2.0, vai no pacote com hash fixado) e abre na mesma lista
  (`devlog.load`). No Android, `adb bugreport` com progresso.
- **Rede HTTP no Windows:** proxy do Android, log de rede de depuração (iPhone e
  Android), detalhe de requisição e resposta, copiar URL e cURL, exportar HAR.
- **Execução de fluxos no Windows:** passos gravados ou um `.yaml` do Maestro,
  com console ao vivo, estrutura do fluxo e exportação para o Maestro. O PyYAML
  entrou no Python do app.
- **Execução (projeto do usuário) no Windows:** abrir, inspecionar, escolher o
  Python, diagnóstico, confirmação explícita antes de rodar, rodar e parar com
  vídeo (Android), console e resumo.
- **Page Objects no Windows:** árvore do projeto, editor com cores de Python,
  salvar com confirmação, estrutura dos passos. Na Hierarquia: copiar XPath,
  localizador ou tudo, e gravar o elemento como passo.
- **Analytics no Windows:** escolher a origem (automático, Android ou cada
  iPhone por cabo), copiar TSV e exportar JSON.
- **Relatório no Windows:** editor de cards e de spec, regras por valor,
  checklist e importação de prints com o OCR do próprio Windows.
- **Gravação e escuta passiva do Android no Windows**, emulador que inicia pela
  tela Início e cartão do aparelho atual.
- **Configurações, paleta de comandos (Ctrl+K) e relato de bug no Windows.**

### Mudado

- `report.import` aceita `ocr_lines`: o texto já lido pelo app (o Windows usa o
  Windows.Media.Ocr; o Mac segue no Vision).
- No Windows, o motor acha o Python instalado (python.org, Program Files, Scoop,
  pyenv-win; nunca o atalho da Microsoft Store) e o PyCharm em `%APPDATA%`.
- Coletas longas (`logarchive.collect`, `bugreport.collect`, `crash.pull`,
  `devlog.load`) correm numa faixa própria do motor, `collect`.

### Corrigido

- Na tela Início do Windows, um emulador desligado oferecia "Usar este
  aparelho"; agora diz "Iniciar emulador" e o liga.
- Teste de fluxo do Windows que falhava às vezes (o estado final mudava antes
  das linhas).

## [3.33.1] - 2026-12-09

### Corrigido

- **iPhone sem cabo conecta no iOS 27.** O UxPlay 1.73.7 recusa a prova de
  código do iOS 27 ("client_proof_len 20 invalid") e o iPhone pedia o código
  sem fim. O receptor agora sobe sem código: quem entra é quem está na mesma
  rede Wi-Fi.
- **A imagem não volta mais para o QR no meio da conexão.** O pareamento fecha
  uma conexão e abre outra; o motor só avisa a queda quando o iPhone fecha a
  última.
- **Sem erros em série no log no modo sem fio.** O espelho antigo não fica mais
  tentando capturar a tela sem aparelho escolhido.

### Mudado

- **A rede em que o PC já está vem primeiro.** Pelo hotspot do PC a imagem
  travava (a placa Wi-Fi divide o rádio com a rede do PC); na mesma rede ficou
  fluida. O painel diz "Conecte o iPhone ao Wi-Fi <rede>" e mostra o QR dessa
  rede só quando você pede ("Mostrar o QR da rede"). O hotspot virou plano B.
- O guia do Espelhar Tela tem 2 passos (sem a tela do código).
- A saída do receptor fica em `airplay.log`, na pasta de logs do Mo baile.

## [3.33.0] - 2026-12-08

### Adicionado

- **iPhone sem cabo pelo AirPlay.** Na Tela do aparelho, com o iPhone
  escolhido, a fonte "Sem fio (AirPlay)" faz do Mo baile um destino do
  Espelhar Tela. O receptor é o UxPlay 1.73.7 (GPL-3.0), compilado do
  código-fonte fixado e rodando como programa à parte, com PIN de 4 dígitos
  novo a cada vez e portas fixas (TCP 7000, 7001, 7100; UDP 6000, 6001, 7011).
  A imagem do iPhone aparece dentro da janela, como a do Android pelo scrcpy.
- **QR do Wi-Fi do hotspot.** O app liga o hotspot do Windows sem mudar a sua
  configuração e mostra um QR que o iPhone lê pela câmera para entrar na rede
  do PC, mais o PIN em destaque. Assim o AirPlay funciona mesmo em rede de
  empresa, que costuma bloquear o Bonjour entre aparelhos.
- **Guia com a tela real do seu iPhone.** "Montar o guia com o meu iPhone"
  captura, uma vez pelo cabo, a Central de Controle, a lista do Espelhar Tela
  e a tela do código; você marca onde tocar. Depois o guia mostra cada tela com
  um anel pulsando no ponto certo, que passa de um passo para o outro.
- Motor: `airplay.start`, `airplay.stop`, `airplay.status`,
  `ios_screen.snapshot` e as notificações `airplay.connected`,
  `airplay.streaming`, `airplay.disconnected` e `airplay.exited`.

### Observações

- Segundo a Apple, receptores AirPlay aprovados usam o chip MFi. O UxPlay não
  tem esse chip e funciona por engenharia reversa: uma versão nova do iOS pode
  quebrá-lo. iPhones gerenciados pela empresa podem ter os destinos de AirPlay
  restritos.
- Precisa do Bonjour instalado no Windows. Por enquanto, só no Windows x64.

## [3.32.0] - 2026-12-08

### Adicionado

- **Android pelo scrcpy dentro da janela (Windows).** Na Tela do aparelho, o
  Android aparece pelo scrcpy a 60 fps, preso dentro da página: a janela do
  scrcpy vira parte da do Mo baile, acompanha o tamanho, a Tela cheia e o
  menu lateral, e some ao sair da página. Por padrão só mostra a tela; a chave
  **Controlar com o mouse** liga o toque e o teclado. Sem scrcpy, a página
  volta às capturas.
- **Escolher sistema e aparelho na própria Tela do aparelho:** Android ou
  iPhone, a lista de aparelhos daquele sistema e o botão de atualizar. A troca
  vale para o app inteiro, como no Início.
- **scrcpy 5.0.1 no pacote do Windows** (`toolsndroid\scrcpy`, x64 e
  arm64), conferido pelo SHA-256 de `tools/windows/android-tools.json`; o
  motor prefere esse ao instalado. Aviso de licença em
  `THIRD_PARTY_NOTICES.md`.
- `scrcpy.start` ganha `embed` e `control` e devolve `pid` e `window_title`;
  notificação nova **`scrcpy.exited`** quando o scrcpy fecha sozinho, com o
  que fazer.

### Corrigido

- Parar o scrcpy deixava órfão o `adb shell` que segura o servidor no
  aparelho; o scrcpy seguinte podia travar logo depois de enviar o servidor.
  Agora a parada leva a árvore inteira. O scrcpy usa o mesmo adb do motor.

## [3.31.0] - 2026-12-08

### Adicionado

- **Tela do aparelho (Windows):** página nova, logo depois do Início, que só
  exibe a tela do aparelho, Android ou iPhone, sem toque, árvore nem
  WebDriverAgent. Abre já mostrando o aparelho escolhido e tem Ligar, Parar,
  Tela cheia e o fps ao vivo.
- **Tela do iPhone sem WebDriverAgent.** Com um iPhone de cabo e o WDA fora do
  ar, o `stream.start` passa a ler a tela pelo serviço de captura do
  Instruments (`source: "ios_screenshot"`), num processo filho do
  pymobiledevice3 que abre o túnel de desenvolvedor uma vez e manda as imagens
  em sequência. Precisa só do Modo de desenvolvedor; a DDI é montada sozinha.
  Dá alguns quadros por segundo. Com o WDA rodando, continua o MJPEG de antes.
- Notificação nova **`stream.error`** (`{device_id, message}`): avisa quando o
  espelho não consegue mais ler a tela, com o que fazer.

### Alterado

- O Espelho do Windows desliga o espelho ao sair da página, em vez de pausar,
  para não disputar o espelho com a Tela do aparelho.

## [3.30.3] - 2026-12-08

### Corrigido

- **Início do Windows com iPhone:** o cartão mostrava o tipo cru
  ("physical · UDID") e o subtítulo falava só em Android. Agora aparece
  "iPhone por cabo", "emulador" ou "simulador", e o subtítulo cita os dois.

## [3.30.2] - 2026-12-08

### Alterado

- **Assinatura do WDA também pelo Impactor.** No primeiro teste com iPhone
  real, o instalador do Sideloadly baixado pelo winget não bateu com o hash do
  manifesto e veio sem assinatura digital. Os textos do app e a documentação
  passam a indicar também o Impactor (MIT, código aberto, versão portátil com
  SHA-256 publicado no GitHub).
- Conferido no iPhone XR com iOS 18.7.12 pelo Windows, sem administrador: o
  túnel userspace do pymobiledevice3 chega aos serviços de desenvolvedor
  (`developer dvt proclist` em 6 s), a imagem de desenvolvedor monta e o
  `developer dvt xcuitest` responde. Só falta o WDA assinado no aparelho.

## [3.30.1] - 2026-12-08

### Corrigido

- **Erro de hierarquia no iPhone físico apontava para um botão que só existe
  no Mac.** Achado no primeiro teste com iPhone real no Windows (iPhone XR,
  iOS 18.7.12): a mensagem mandava usar "Iniciar WebDriverAgent na tela
  inicial". Agora, com iPhone de cabo, ela manda clicar em "Ligar espelho" e
  repete o erro do lançador do WDA quando houver um (por exemplo, WDA não
  instalado no iPhone).

## [3.30.0] - 2026-12-08

### Adicionado

- **iPhone físico no Windows, sem Mac e sem custo** ([ADR 0010](docs/adr/0010-ios-no-windows.md)).
  O iOS deixa de ficar escondido no Windows: com o iPhone no cabo, o Mo baile
  lê Analytics, rede, toque, árvore e espelho. O simulador continua só no Mac.
  - **Ambiente e Início:** o grupo iOS do Windows confere o serviço da Apple
    (Apple Mobile Device Service, porta 27015) e o pymobiledevice3. Faltando o
    serviço, a tela Ambiente oferece instalá-lo pelo winget
    (`Apple.AppleMobileDeviceSupport`, uma permissão de administrador). A
    tela Início mostra o cartão iOS e os iPhones conectados.
  - **Analytics e logs CFNetwork por cabo no Windows**, com textos de erro que
    dizem "computador" em vez de "Mac" e saída UTF-8 no processo filho.
  - **Rede por `pcapd`** (`ios_pcap.start`, `ios_pcap.stop`,
    `ios_pcap.summary`, Windows e Mac): captura pelo próprio iPhone, sem
    proxy, certificado nem Modo de desenvolvedor. Vê hosts, DNS, SNI, bytes e
    tempos por app; o corpo HTTPS não. Leitor pcapng próprio, sem dependência
    nova. As conexões entram na aba Rede como `proxy.event` com
    `protocol: "pcap"`, e o `proxy.diagnose` não as conta como túnel.
  - **WebDriverAgent sem Mac** (`wda.start` com UDID de aparelho, `wda.stop`
    novo): confere o Modo de desenvolvedor, monta a DDI, sobe o runner que a
    pessoa assinou com o próprio Apple ID e encaminha as portas 8100 e 9100.
    Reserva: go-ios. O `wda.status` informa quantos dias faltam para a
    assinatura vencer (perfil de provisionamento ou estimativa de 7 dias) e
    avisa a 2 dias do fim.
  - **`devices.list`** traz o iPhone físico com `kind: "physical"`; print de
    tela pelo `/screenshot` do WDA e abrir ou fechar app pelo WDA.
  - O pymobiledevice3 (GPL-3.0) roda só em processo filho; o motor continua
    MIT.
- **Pacote do Windows com as pré-condições do iPhone dentro.**
  - O Python embutido traz o `pymobiledevice3==11.72.0` e as dependências
    fixadas em `tools/windows/requirements-embed.txt`. O `._pth` ganhou
    `win32` e `win32\lib`, e as DLLs do pywin32 vão ao lado do `python.exe`.
  - `tools\ios` traz o `ios.exe` do go-ios 1.3.2 (MIT) e o
    `WebDriverAgentRunner-Runner.zip` do Appium 16.15.3 (BSD-3-Clause), sem
    assinatura. Os dois são conferidos por SHA-256 em
    `tools/windows/ios-tools.json`, no empacotamento e no
    `verify_windows_app.py`, que também roda o pymobiledevice3 do Python
    embutido.
  - `THIRD_PARTY_NOTICES.md` novo. O Apple Mobile Device Support não vai no
    pacote: vem da Apple pelo winget.
  - `instalar-windows.ps1` tem os alvos `apple-mobile-device`, `ios-device` e
    `ios` (os dois juntos), e o `tudo` os inclui.
  - O zip x64 fica com 219,6 MB (o Python embutido ganhou 170 MB). O maior peso é o ffmpeg
    do PyAV, que o pymobiledevice3 exige.
  - No pacote arm64 faltam o `lzfse` e o `pylzss`, que não têm wheel para
    ARM64. Lá funcionam Analytics e Rede, mas montar a DDI e lançar o WDA não.
- **App do Windows:** o Início e o Ambiente mostram o iPhone físico e
  escondem só o que é do simulador e do Xcode. Com um iPhone escolhido,
  "Ligar espelho" sobe antes o WebDriverAgent, com progresso, Cancelar e o
  aviso de quantos dias faltam para a assinatura vencer. A tela nova **Rede do
  iPhone** liga e para a captura pcap, com filtro por app, e mostra as conexões
  e os nomes DNS a cada 2 s. Cada item do Ambiente ganhou o
  botão "Copiar comando de instalação". O app passa `MOBAILE_TOOLS_DIR` ao
  motor, para o lançador do WDA achar o go-ios.

## [3.29.5] - 2026-12-02

### Corrigido

- **Lista de aparelhos vazia na partida a frio do adb.** Achado na primeira
  conferência do app do Windows: com o servidor adb parado, a tela Início e a
  lista de aparelhos chamavam `adb devices` juntas. Uma subia o daemon, as
  outras saíam com "cannot connect to daemon" e a lista voltava vazia. Agora,
  quando o adb falha por daemon fora do ar, o motor sobe o servidor sob uma
  trava e repete o comando uma vez. Reproduzido com três chamadas paralelas
  antes e depois da correção.
- **Pasta do app presa pelo servidor adb (Windows).** O motor embutido subia
  com a pasta do app como pasta de trabalho. O servidor adb que ele sobe
  continua no ar depois que o app fecha e herdava essa pasta, então não dava
  para atualizar, extrair por cima nem apagar o Mo baile enquanto o adb
  rodasse. Agora a pasta de trabalho é `%LOCALAPPDATA%\Mo baile`.
- **Botão cortado nos cartões de aparelho do Início (Windows).** A altura
  mínima de 110 do cartão não cabia título, linha, botão e margem: o botão
  "Usar este aparelho" saía cortado embaixo.
- **Barra do motor (Windows)** dizia "Motor 3.29.5 pronto. · nenhum aparelho";
  o ponto antes do separador saiu.
- **`tools/generate_fixtures.py` no Windows.** O `workspace.*` trocava só o
  `HOME`, e no Windows o `Path.home()` lê o `USERPROFILE`, então as chamadas
  iam para a pasta Documentos de verdade. Agora os dois são trocados.
  - O gerador ainda lê o ambiente real (Xcode, Appium). Rodado no Windows, ele
    reescreve a parte de iOS da fixture. Até isso ser isolado, no Windows suba
    só as linhas de versão da fixture e gere a fixture completa no Mac.

## [3.29.4] - 2026-11-30

### Corrigido

- **`qa/run_all.py` no Windows.** O encerramento de um fluxo travado usava
  `os.killpg`. No Windows ele passa a usar `taskkill /T /F`, com o fluxo num
  grupo de console próprio.

### Adicionado

- **Handoff para seguir no Windows**
  ([docs/status/HANDOFF_WINDOWS_2026-11-30.md](docs/status/HANDOFF_WINDOWS_2026-11-30.md)):
  o que o CI prova, a conferência visual que falta e as pendências.
  - Os fluxos de ponta a ponta com aparelhos falsos ainda não rodam no
    Windows, porque os falsos são scripts sem extensão.

## [3.29.3] - 2026-11-30

Fecha o CI do Windows. Na 3.29.2, o app WinUI 3 já tinha compilado em x64 e
arm64, o pacote já tinha passado no `verify_windows_app.py` (com o handshake do
Python embutido) e o `MoBaile.exe` já tinha aberto com o motor de pé.

### Mudado

- O teste do SIGTERM no meio do desmonte é pulado no Windows. Lá, o
  `send_signal(SIGTERM)` vira `TerminateProcess`, que encerra o processo na
  hora. O front do Windows encerra o motor pelo `engine.shutdown` e pelo fim do
  stdin, e nunca por sinal.

## [3.29.2] - 2026-11-30

Segunda rodada do CI do Windows. A suíte do motor foi de 173 falhas para 15, e
estas correções fecham as que eram defeito de verdade no Windows.

### Corrigido

- **A Execução não terminava no Windows** quando o projeto deixava um processo
  filho de pé (um Appium, um `sleep`) segurando a saída. O processo do projeto
  agora entra num Job Object, que a parada encerra com a árvore inteira, mesmo
  depois que o principal saiu (`compat.track_process_group`).
- **Interpretador do projeto no Windows:**
  - "executável" agora segue a extensão (`PATHEXT`), e não o
    `os.access(X_OK)`, que no Windows diz sim para qualquer arquivo;
  - o venv é procurado também em `Scripts\python.exe`.
- **App WinUI, primeiro build:**
  - o dicionário de tema tinha itens antes e depois do `ThemeDictionaries`
    (WMC0035);
  - os estilos passaram para o `App.xaml`;
  - as funções do `x:Bind` agora são qualificadas;
  - entrou o `EnableMsixTooling`, para os `Assets` de um app sem pacote.

### Mudado

- Os testes que dependem de permissão POSIX, de ferramenta falsa em shell ou
  do PyCharm do macOS são pulados no Windows, com o motivo à vista no
  `conftest.py`. Também é pulada a janela entre conferir e abrir, que o ADR
  0009 já registrava.

## [3.29.1] - 2026-11-30

Correções da primeira rodada do CI do Windows. O núcleo C# e o motor real,
sob o cliente C#, já tinham passado no Windows.

### Corrigido

- **O código do app WinUI não tinha ido no commit.** A regra `*.app/` do
  `.gitignore`, feita para os bundles do Mac, pegava a pasta `MoBaile.App/`,
  porque o Git do macOS não diferencia maiúsculas de minúsculas.
- **Leituras e gravações que ainda usavam API só do POSIX:**
  - os arquivos do projeto (aba Execução) usavam `O_DIRECTORY` e `dir_fd`;
  - o `console.log` da execução e o rastro de sincronia dos flows usavam
    `O_NOFOLLOW` e `getuid`;
  - a leitura do editor de Page Objects usava `O_NOFOLLOW`.

  Agora passam por `mobaile.compat.open_no_follow` e `owned_by_me`.
- **Porta ocupada no proxy, no Windows.** O `SO_REUSEADDR` deixava o proxy
  "subir" numa porta já ocupada, e o tráfego ia para o outro processo. No
  Windows ele não é mais ligado.

### Mudado

- **A suíte do motor roda no Windows.**
  - Nos testes, o `HOME` isola a casa do usuário também no Windows.
  - O que não se aplica ao Windows fica numa lista única no `conftest.py`, com
    o motivo de cada item: bits de permissão POSIX, ferramentas falsas em shell
    script e ferramentas só do macOS.

## [3.29.0] - 2026-11-30

Primeira versão para Windows: um app nativo em WinUI 3 com o mesmo motor do
Mac. O motor passou a rodar no Windows, e o contrato agora é conferido também
em C#. A decisão e as alternativas estão no
[ADR 0009](docs/adr/0009-app-windows-winui.md), e o guia em
[docs/WINDOWS.md](docs/WINDOWS.md).

### Adicionado

- **App do Windows** (`apps/MoBaileWin`), para Windows 10 e 11, x64 e ARM64:
  - Telas: Início, Espelho e Hierarquia Android (toque, digitação, inspeção e
    filtro), Analytics ao vivo, Relatório (auditoria e exportação), Ambiente e
    Ajuda.
  - Mica, identidade Praia no acento e atalhos Ctrl+0 a Ctrl+4 e F1.
  - O motor desce em ordem ao fechar a janela e pausa o espelho com ela
    minimizada.
- **Pacote sem instalar nada:**
  - zip com `MoBaile.exe`, .NET e Windows App SDK embutidos;
  - Python 3.13.17 oficial conferido por SHA-256, com o `sys.path` fechado;
  - Pillow e requests em versões fixas.

  `tools/package_windows_app.ps1` gera o zip, e
  `tools/windows/verify_windows_app.py` confere a versão, que o motor é idêntico
  e o handshake.
- **`MoBaile.Core`**, com 45 testes que rodam em qualquer sistema:
  - cliente JSON-RPC com prazo por método, `$/cancelRequest` e queda do motor;
  - contrato pelas mesmas fixtures do Swift;
  - motor real ponta a ponta;
  - projeção do toque, view models e guias da Ajuda.
- **Workflow Windows** no CI:
  - a suíte do motor no `windows-latest` (Python 3.12 e 3.13);
  - o núcleo C# no Windows e no Linux;
  - o pacote x64 e arm64 conferido;
  - o `MoBaile.exe` aberto, com o motor subindo como filho.
- `make test-dotnet`.

### Mudado

- **Motor portável.** O que muda entre sistemas fica em `mobaile/compat.py`:
  - **Links:** sem `O_NOFOLLOW`, link simbólico e junção do NTFS são recusados
    pelo caminho.
  - **Escrita atômica:** sem `dir_fd`.
  - **Parada da Execução:** CTRL_BREAK, depois `taskkill /T` e
    `taskkill /T /F`.
  - **stdio do protocolo:** UTF-8 com LF.
  - **Pastas:** logs em `%LOCALAPPDATA%\Mo baile\Logs` e dados em
    `%APPDATA%\Mo baile`.
  - **Ferramentas:** o adb e o scrcpy também são procurados no SDK do Android e
    no winget.
- O script do flow roda com stdio em UTF-8, para o emoji do log não derrubar o
  filho no Windows.

### Corrigido

- O motor não subia no Windows: o `signal.SIGKILL` no nível do módulo
  `project_run` derrubava o import antes de qualquer tela.

## [3.28.0] - 2026-11-19

Fecha a conferência dos eventos de vendas on-line do GA4 e refaz a edição e a
leitura da aba Relatório com textos grandes. A análise de design, com as
recomendações RE-01 a RE-08, está em
[docs/melhorias/2026-11-19-relatorio-edicao/](docs/melhorias/2026-11-19-relatorio-edicao/),
e os prints de antes e depois em `docs/design/telas/textos-grandes/`.

### Adicionado

- **Regras novas na spec** ([ajuda do Relatório](docs/ajuda/report.md)):
  - **`item_id|item_name`**: uma chave com `|`, no evento ou no item, passa se
    qualquer uma das chaves atender. É a regra do GA4 para cada item. O obtido
    mostra qual chave veio (`item_name=Tee`).
  - **`[soma_itens]`** no `value`: o valor tem de ser um número igual à soma de
    `price × quantity` dos itens, sem frete nem imposto, com margem de um
    centavo. Sem `quantity`, o item conta 1. Item sem `price` numérico diz o
    motivo em vez de somar errado. No TSV do GA4, que não traz os itens, a
    regra fica como "não exportado".
- **Editor de JSON** para o valor `items` (RE-03): a célula mostra um resumo
  ("lista · 2 itens · item_id, price") e abre uma folha com o JSON formatado.
  - A folha confere o JSON a cada tecla e mostra a linha e a coluna do erro em
    português.
  - Aplicar (⌘↩) só fica ligado quando o JSON é válido.
- **Inserir Regra** ao lado de cada valor e **Regras dos Valores** (?) no
  cabeçalho do editor (RE-08).

### Mudado

- **Erro no próprio campo** (RE-02), no Quadro, na Tabela e no formulário do
  inspector, com borda e frase logo abaixo.
  - O erro só aparece depois que você sai do campo ou tenta gravar, e some
    assim que o valor fica válido.
  - As frases dizem o que fazer ("Dê um nome ao parâmetro ou remova a linha.").
  - O cabeçalho do editor mostra "N para corrigir", que leva ao primeiro erro.
  - A Tabela ganhou uma coluna de situação e uma barra com a frase da linha
    escolhida e Próximo Problema (⌘').
  - Regra digitada errada (`[soma_item]`) vira aviso amarelo, com a sugestão,
    e não impede gravar.
- **Linha vazia sai ao gravar** (D3): "Adicionar" não cria mais um erro antes
  de você digitar.
- **Linhas chave e valor que acompanham o texto** (RE-05):
  - a largura da chave vem do conteúdo, e o valor quebra em até 4 linhas;
  - no inspector estreito, chave e valor empilham;
  - Seção, Título, Evento e Observação crescem com o texto;
  - remover tem alvo de 24×22 pt.
- **Teclado** (RE-06):
  - Adicionar leva o foco para a linha nova;
  - Return passa da chave ao valor e do valor à próxima linha;
  - Esc num campo do formulário do inspector termina o campo em vez de
    cancelar o card.
- **Um lugar de edição por vez** (RE-07): com o editor da spec aberto, o
  Editar do inspector fica desligado, e vice-versa, com o motivo no tooltip.
  Antes os dois editavam o mesmo card sem se ver, com dois ⌘S.
- **Validação agrupada por item** (RE-01):
  - parâmetros do evento no topo e um grupo por item, que abre sozinho quando
    diverge ("Item 4 · SKU-10004 · 2 de 2 divergem");
  - recorte Todos | Divergentes, que começa em Divergentes quando há mais de
    12 linhas;
  - Parâmetro com largura fixa, e obtido e esperado empilham no painel
    estreito;
  - na aba Disparo, um grupo por item no lugar do JSON cortado em 3 linhas.
- **Tabela da auditoria** (RE-04):
  - Evento e Divergências vêm logo depois do Status;
  - Divergências mostra um resumo ("value · items: 3 itens") e ordena pelo
    número de falhas;
  - Horário e Disparos começam ocultos;
  - as colunas podem ser reexibidas, reordenadas e redimensionadas, e a
    escolha fica guardada.

### Corrigido

- Disparos anteriores com dezenas de divergências viravam um parágrafo
  enorme. Agora aparecem as 3 primeiras, e o resto fica no tooltip.


## [3.27.0] - 2026-11-19

Correções que saíram da validação contra os eventos de vendas on-line do GA4
(`add_to_cart`, `begin_checkout`, `purchase` e os outros 11 da seção).

### Mudado

- **Relatório: todos os itens de `items` são conferidos, e não só o
  primeiro.** O item `i` do log segue o item `i` da spec, e os itens que
  sobram seguem o último item dela. Assim, a regra de um card com um item só
  (o caso comum, ex.: `item_id: [preenchido]`) vale para cada item do evento.
  Antes, um 2º item sem `item_id` passava. A divergência aponta o item:
  `items[1].item_id`.
  - **Atenção:** um card com valor fixo no item (ex.: `item_id: 1001`) agora
    exige esse valor em todos os itens do evento. Se o evento tem itens
    diferentes de propósito, liste um item por posição na spec.

### Corrigido

- **Vírgula dentro do valor não corta mais o valor.** O Bundle do Firebase não
  põe aspas nos valores. Por isso, `value=30,03` era lido como `30` e
  `item_name=Camiseta, verde` como `Camiseta`, sem aviso, e um valor errado
  podia passar como OK. Agora um trecho só abre um parâmetro novo quando começa
  com `chave=`.
- **Escuta ao vivo do Analytics (Android): `items` vira uma lista com um objeto
  por item.** Antes, `items` aparecia como o texto `[Bundle[{item_id=…`, e os
  campos do último item apareciam como se fossem do evento. A escuta e o
  Relatório agora usam o mesmo leitor (`adapters/firebase_bundle.py`). O
  formato de `params` em `analytics.event` está em
  [docs/PROTOCOLO_RPC.md](docs/PROTOCOLO_RPC.md).

## [3.26.1] - 2026-11-19

### Adicionado

- **Instalador de um comando** (`tools/instalar.sh`): no Terminal,
  `curl -fsSL https://raw.githubusercontent.com/francisco-efjr/mo-baile/main/tools/instalar.sh | bash`.
  Não passa pelo bloqueio do macOS ("A Apple não pôde verificar se o item …
  está livre de malware"), que um colega encontrou ao abrir o zip baixado pelo
  navegador.
  - Confere o Mac: Apple Silicon, macOS 14+ e o app fechado.
  - Baixa o último release e confere o SHA-256.
  - Instala em Aplicativos, ou em `~/Applications` numa conta sem
    administrador.
  - Monta o Python do Mo baile, um CPython 3.12 próprio e fixo por SHA-256,
    com Pillow e requests. Não usa Homebrew nem pede senha.
  - Sobe o motor para conferir e abre o app.
  - Detalhes, limites e como foi testado em
    [docs/INSTALACAO.md](docs/INSTALACAO.md#instalador-de-um-comando-3261).
- **Workflow Instalador:** roda o script num Mac zerado (macOS 15 e 26), abre
  o app e espera o motor subir com o Python montado pelo instalador. Roda a
  cada mudança no script e depois de cada release.

### Corrigido

- **README e notas do release:** o "clique direito › Abrir" não libera mais
  apps não notarizados desde o macOS 15. O caminho manual agora é **Abrir
  Mesmo Assim**, que fica disponível por cerca de uma hora depois da
  tentativa, e o instalador de um comando vem primeiro.

## [3.26.0] - 2026-11-18

### Adicionado

- **Atualização dentro do app:** quando sai versão nova, o Mo baile mostra
  uma faixa e uma notificação do macOS com **Atualizar**
  ([ADR 0008](docs/adr/0008-atualizacao-no-lugar.md)).
  - **Atualizar** baixa o zip do release, confere a assinatura Ed25519 (`.sig`,
    chave pública embutida no app) e valida o app novo: mesmo bundle id, a
    versão anunciada e a assinatura de código íntegra. O app continua em uso
    durante o download, e dá para cancelar.
  - **Reiniciar e Atualizar** troca o app no mesmo lugar, fecha o Mo baile
    pelo encerramento normal (que desfaz o proxy do aparelho) e abre a versão
    nova. Se a troca falhar, o app anterior volta ao lugar e a faixa mostra o
    motivo, com **Baixar** para trocar à mão.
  - Sem como instalar no lugar (app fora de Aplicativos, pasta sem permissão
    ou release sem `.sig`), o botão vira **Baixar**, como antes.
- **Consulta periódica:** com o app aberto, uma consulta ao GitHub a cada duas
  horas, em vez de uma por dia só ao abrir. A notificação sai uma vez por
  versão; **Lembrar Amanhã** e **Ignorar Esta Versão** continuam valendo.
- O workflow de release assina o zip com o secret `MOBAILE_UPDATE_SIGNING_KEY`,
  confere a assinatura contra as chaves do app e publica `<zip>.sig`
  (`tools/update_signing.swift`, [docs/RELEASE.md](docs/RELEASE.md)).

### Notas

- Quem está na 3.25.0 ou antes atualiza para a 3.26.0 uma vez à mão (a faixa
  antiga avisa e abre o download). Daí em diante, o clique basta.
- O app continua sem Developer ID: depois de atualizar, o macOS pode pedir de
  novo as permissões do app.

## [3.25.0] - 2026-11-17

### Adicionado

- **Log de eventos em TSV do Google Analytics:** a auditoria do Relatório
  aceita o arquivo de "Fazer o download dos dados" (TSV) de uma exploração do
  GA4 (`services/report/ga4_tsv.py`).
  - Cada linha com métrica maior que zero vira um evento, uma vez por
    plataforma quando o export é pivotado por sistema operacional.
  - As dimensões viram parâmetros, e `firebase_screen` vira `ga_screen`, como
    no logcat. `(not set)` conta como exportado e vazio.
  - Só as dimensões exportadas são conferidas. O que a spec pede e o export
    não traz aparece como **não exportado**, sem contar como divergência: no
    app, no bloco e no relatório HTML.
  - O export não tem ordem de disparo: vale a combinação que atende à spec, e
    as outras viram aviso de disparo anterior divergente.
  - Contrato: `checks[].exported: false` e `exported_fields` só aparecem com o
    TSV, e o resultado de um logcat não muda.

## [3.24.1] - 2026-11-16

### Corrigido

- CI do repositório público: o `ruff` fica fixo na 0.16.6 (uma versão nova
  trouxe regra nova e reprovava código que não mudou), e a conferência das
  fixtures ignora o tamanho em bytes do checklist em HTML, que muda com a pasta
  temporária de cada sistema (Mac × Linux). Nada muda no app.

## [3.24.0] - 2026-11-16

Liberação pública: o Mo baile passa a se apresentar como produto em
desenvolvimento, ensina cada área por dentro, recebe relatos de bug, avisa de
versão nova e roda o Relatório fora do macOS. Rodada em
`docs/melhorias/2026-11-16-liberacao/`.

### Adicionado

- **Ajuda do Mo baile (⌘? ou o botão ? da barra):** guia curto por área, com
  passo a passo, exemplo prático, recursos e problemas comuns, abrindo no da
  área atual. Os mesmos guias estão em `docs/ajuda/` no GitHub.
- **Produto em desenvolvimento:** selo **Beta** na barra de status, aviso na
  primeira abertura de cada versão maior e *Sobre o Mo baile* com o aviso e o
  crédito.
- **Relatar um Problema (⇧⌘B, selo Beta, rodapé da barra lateral, menu
  Ajuda):** título, área, o que fez, o que esperava, o que aconteceu, anexos
  validados e dados do ambiente só quando marcados, com prévia. Abre a issue
  no GitHub pelo formulário novo `bug-app.yml` e mostra no Finder a pasta com o
  relato e os anexos.
- **Aviso de versão nova:** uma consulta por dia ao GitHub Releases, com uma
  faixa que oferece Ver Novidades, Baixar, Lembrar Amanhã e Ignorar Esta
  Versão. Também em *Mo baile › Buscar Atualizações…*. Desliga em
  *Ajustes › Geral*.
- **Relatório e Analytics no navegador, para Windows e Linux:**
  `python -m mobaile.web` sobe uma página local (só em 127.0.0.1, com token
  por sessão) que audita um log contra a spec e lê um logcat salvo. ADR 0007.

### Alterado

- README e notas do release: aviso de beta, só Apple Silicon, primeira
  abertura pelo caminho da Apple (Abrir Mesmo Assim), seções de atualização,
  Windows/Linux e relato de bugs.
- Dados de teste, maquetes e capturas sem nome, caminho ou identificador da
  máquina de desenvolvimento.

## [3.23.0] - 2026-11-12

### Adicionado

- **Área Execução (⌘6): rodar o projeto de automação do dono como no PyCharm,
  sem sair do Mo baile.** Abrir a pasta do projeto, ler o `main` sem executar
  nada (config ativa do `init(...)`, alternativas comentadas, suítes,
  `executar(squad, feature)`, features e cenários), escolher o interpretador
  (run configuration, SDK do PyCharm, `.venv` ou manual), conferir os
  pré-requisitos no doctor e rodar com console ao vivo, vídeo da tela (scrcpy
  no Android, `simctl` no simulador) e resultado Passou/Falhou/Indeterminado
  pelo resumo do behave, mesmo quando o `main` engole a exceção. Cada execução
  fica em `~/Documents/Mo baile/Execuções/<projeto>/<data-hora>/` com
  `console.log`, `video.mp4` e `resumo.json`. Fase B1 do estudo
  `docs/research/execucao-projeto-externo-pycharm.md`.
- **Travas:** o projeto do dono é só leitura (nada é gravado na pasta dele);
  o Python do projeto só roda depois de "Confiar neste projeto?", e a
  confiança cai se interpretador, entrada ou envs mudarem; config de nuvem
  (Kobiton ou hub fora da máquina) é recusada, e hub não confirmado pede
  confirmação; segredos das configs e envs nunca aparecem na tela, no log ou
  no disco; enquanto o projeto roda, o inspetor, a escuta e os flows não
  disputam o aparelho.
- RPCs `project.open/list/forget/inspect/configure/trust/doctor` e
  `run.start/stop/status`, notificações `run.log` e `run.finished`
  (`docs/PROTOCOLO_RPC.md`).

## [3.22.0] - 2026-11-11

### Adicionado

- **Todos os clicáveis com a fluidez do botão Projeto.** Abrir e fechar o
  Inspector (toolbar, faixa de tool windows, ⌥⌘I) e o − da árvore agora usam a
  mesma mola de painel do Projeto; o inspector também anima quando some sozinho
  no Início e no Ambiente. Pastas do Projeto e nós da Hierarquia abrem com a
  mola curta e o chevron gira. Detalhes por seleção (Rede, Analytics,
  Relatório, Atributos), abas de arquivo, segmentados de conteúdo e a troca de
  aparência trocam com crossfade de 180 ms. Checklist em
  `docs/melhorias/MOTION_CLICAVEIS_2026-11-11.md`.
- **Reduzir movimento do macOS respeitado em todo o app**, também nas
  animações disparadas pelos atalhos.

## [3.21.1] - 2026-11-10

### Corrigido

- **Editor de spec: a Tabela cabe na janela padrão.** As colunas somavam mais
  que a área na janela de 1280 pt e a coluna Valor saía cortada, com rolagem
  horizontal. As larguras ideais foram reduzidas; a Valor fica com o que sobra.

## [3.21.0] - 2026-11-10

### Adicionado

- **Relatório: editor de spec dentro do app.** "Editar Spec" (menu da spec e
  cartão da spec aberta) e o "Abrir no Editor" da revisão da importação abrem
  os cards na própria aba, no lugar da auditoria, em dois modos: **Quadro**
  (um quadro por card, agrupado por seção, com título, evento, parâmetros,
  variações, observação e o print num clique) e **Tabela** (uma linha por
  parâmetro, com nome e valor editáveis na célula). A busca da toolbar filtra
  os cards. Evento vazio, parâmetro sem nome ou repetido e JSON quebrado são
  apontados no card enquanto se digita; o card que a validação do motor
  recusa fica destacado. Salvar (⌘S) grava só os cards alterados, de uma vez,
  e audita de novo. O rascunho da importação que ainda não valida também
  abre. O editor externo continua em "Abrir em Editor Externo".
- `report.cards` (todos os cards da spec, com `spec_error`) e
  `report.cards_update` (vários cards numa gravação só, com a spec validada
  uma vez).

## [3.20.0] - 2026-11-09

### Adicionado

- **Relatório: dados opcionais na exportação.** Exportar abre uma folha com
  Versão, Número da conta, Cooperativa e Código do usuário, todos opcionais
  (Pular exporta sem eles; os valores ficam lembrados). O que for preenchido
  aparece no topo do relatório HTML, junto à plataforma, ao período e à data.
  `report.export` aceita `info` com `versao`, `conta`, `cooperativa` e
  `codigo_usuario`.
- **Checklist: Dados do teste.** Bloco para preencher antes de conferir: nome,
  data e hora de início e fim, versão do app, plataforma testada, ambiente,
  número da conta, cooperativa e código do usuário. Os dados ficam no
  navegador, vão gravados no HTML pelo **Salvar** (que avisa quantos faltam) e
  entram no cabeçalho do Markdown copiado como `- Rótulo: valor`; um `.md`
  com esses campos repreenche o formulário ao exportar de novo.

## [3.19.0] - 2026-11-06

### Adicionado

- **Checklist: estado de bug, copiar por tag e Salvar.** Cada item ganha um X
  ao lado da caixa para marcar bug de desenvolvimento ou do protótipo que vai
  gerar correção; no Markdown ele vira `[!]` (pendente `[ ]`, conferido `[x]`).
  Novo bloco e filtro "Bugs" (tecla 5). Cada item tem um botão de copiar o
  valor da tag (o lado direito do `=`). "Salvar" (tecla s) baixa uma cópia do
  próprio HTML com o que já foi conferido gravado nele, para reabrir em
  qualquer navegador.

## [3.18.1] - 2026-11-05

### Alterado

- **Botão Checklist na barra do Relatório, assim que a spec abre.** O checklist
  é só das telas importadas do Figma: não precisa de log nem de auditoria.
  O botão (e "Exportar Checklist…" no menu Arquivo) exporta direto, sem
  painel: usa o `.checklist.md` ao lado da spec ou, se a spec não veio da
  importação, gera um a partir dela. `report.checklist_export` aceita
  `spec_path`.

## [3.18.0] - 2026-11-05

### Adicionado

- **Checklist de conferência ao importar os prints do Figma.** Junto do
  rascunho da spec e da revisão, a importação grava `<spec>.checklist.md`:
  card a card, os parâmetros esperados, um item para cada dúvida do OCR (⚠) e
  um item para cada disparo a conferir (fluxo x variação, os mesmos que a
  auditoria valida). É Markdown comum: dá para marcar `[x]` em qualquer editor.
- **Exportar Checklist… no padrão do design system.** O `.checklist.md` vira um
  HTML único e offline com a identidade do app (a mesma casca do relatório
  exportado): anel de progresso, filtro Pendentes / Feitos / Revisar OCR,
  busca, tema claro e escuro, impressão e "Copiar Markdown" com as marcações.
  Fica no menu Arquivo, no menu da spec e na revisão da importação. Método RPC
  novo `report.checklist_export`; `report.import` devolve `checklist_path`.

## [3.17.3] - 2026-11-05

### Corrigido

- **O rodapé do editor mostra a hora em 24 h.** Num Mac com relógio de 12 h,
  "salvo às 14:32" aparecia como "salvo às 02:32". O teste da release da 3.17.2
  pegou isso no runner do GitHub.

## [3.17.2] - 2026-11-04

### Corrigido

- **Testes da cadência do espelho estáveis no runner do CI.** Os testes exigiam
  25 capturas em 0,5 s, e o Mac do GitHub fez 18. Isso derrubou a release da
  3.17.1. Agora eles conferem que a cadência nunca cai para a ociosa, com um
  piso folgado. O motor não mudou.

## [3.17.1] - 2026-11-04

### Corrigido

Correções da revisão independente dos perfis de desempenho, que ficaram de
fora da 3.17.0:

- **O perfil nunca encolhe o histórico de rede e analytics.** No Equilibrado e
  no Leve, a 3.17.0 cortava os eventos já capturados (analytics 5.000 → 2.000).
  Com isso, o Relatório com `source: "session"` acusava "não disparado" um
  evento que tinha disparado. Agora o teto é o mesmo em todos os perfis. O
  Leve só encurta o corpo das capturas novas. Quando o teto estoura, o motor
  avisa uma vez e marca `perf.status.history_full`.
- **O modo leve visual não fica preso com o motor vivo.** Qualquer resposta
  do motor tira o freio local.
- **O espelho não fica pausado com a janela à vista.** Isso acontecia quando
  um flow terminava no instante em que a janela voltava. Um `stream.resume`
  que falha agora é repetido com recuo.
- **O espelho que acabou de iniciar já usa o perfil escolhido**, mesmo
  quando o perfil muda durante o `stream.start`.
- **Sensores do Mac:**
  - os observadores e a fonte de pressão de memória são liberados ao fechar;
  - a pressão de memória e a visibilidade da janela partem do estado atual;
  - a política de animação passou a ser injetável, o que evita testes
    instáveis.

## [3.17.0] - 2026-11-04

### Adicionado

- **Âncora por passo gravado.** A gravação guarda, em cada passo, um elemento
  estável da tela, o mais perto do alvo e fora dele: um resource-id único ou
  um texto curto, único e sem número. A reprodução espera a âncora antes de
  agir, por até 5 s, e cobre a tela intermediária em que o seletor do passo já
  aparece. Campo editável, senha, e-mail, indicador e elemento de outro
  pacote nunca viram âncora. No YAML exportado, só a âncora por id entra, como
  `extendedWaitUntil` opcional. Depois de duas âncoras que não aparecem, as
  outras daquele flow deixam de ser esperadas.
- **Ajustes › Geral › Ao rodar automação: "Abrir o app do zero antes do
  primeiro passo".** O Rodar Automação (⌘R) fecha e abre o app gravado antes
  de começar, para o primeiro passo sair sempre da mesma tela. Só no Android.

- **Aba Page Objects no modelo do PyCharm.** O editor grava os caracteres
  exatamente como digitados: sem aspas inteligentes, sem correção, sem soft
  wrap, Tab com 4 espaços, LF e UTF-8 sem BOM no arquivo. Os caracteres
  especiais (NBSP, ZWSP, bidi…) aparecem como etiqueta. Usa JetBrains Mono e o
  esquema de cores do PyCharm (Ajustes › Geral › "Cores do editor" volta à
  paleta do app). O rodapé imita a status bar do PyCharm. O painel Projeto
  mostra `pages/`, `locators/` e `flows/` e abre arquivos em abas, pelos RPCs
  novos `workspace.tree`, `workspace.read` e `workspace.write`.
- **Perfis de desempenho e modo leve.** Ajustes › Desempenho: Completo,
  Equilibrado, Leve e Automático, que escolhe pelo estado do Mac. O espelho
  pausa com a janela oculta (`stream.pause`/`stream.resume`) e reduz a captura
  com a tela parada. Há badge e comando do modo leve.

### Mudado

- **Relatório HTML exportado com o nome do projeto:**
  `relatorio_<projeto>_<plataforma>_<dd-mm-aaaa>.html`.
- **`launchApp` espera o app ficar em primeiro plano** (até 10 s) antes de
  ler a tela. O `monkey` volta antes de a activity abrir. No emulador, o
  launcher ainda estava em foco 0,4 s depois. Um pedido de permissão por cima
  do app conta como app aberto.

## [3.16.0] - 2026-10-28

### Mudado

- **A automação espera a tela do aparelho chegar antes de agir.** No moto g55
  a tela passava por uma etapa intermediária que ficava igual por até 2 s, e o
  "duas leituras iguais" a aceitava como pronta: o passo seguinte tocava nela.
  Agora:
  - o passo gravado por coordenada só toca quando o elemento sob o ponto é da
    mesma classe da gravação; no prazo, toca e avisa no log;
  - tela com indicador de carregamento visível (spinner, `ProgressBar`
    quadrado, id `loading`/`shimmer`/`skeleton`, "Carregando…") não conta como
    pronta, por até 5 s; barra de progresso horizontal não conta;
  - alvo achado no meio de uma transição é procurado de novo na tela parada,
    e o toque vai para onde ele está agora; alvo desabilitado espera até 2 s;
  - a digitação espera um campo com foco (Android) e avisa, sem mostrar o
    valor, se o campo não ficou com o texto;
  - o prazo de busca conta da última ação, como no Maestro, e recomeça a cada
    tentativa do `retry` e no `onFlowComplete`;
  - `scrollUntilVisible` tolera uma leitura vazia em vez de falhar na hora.

### Adicionado

- **Linha `sincronia:` no log de cada passo**, com o tempo, as leituras e o
  motivo da espera ("indicador de carregamento sumiu em 1,2 s").
- **Rastro das telas de um flow que falha** em `~/Library/Logs/Mo baile/flow-rastro/`
  (as últimas 60 telas diferentes, arquivos só do dono, com os valores de
  `${VAR}` mascarados, 5 execuções guardadas). `MOBAILE_FLOW_TRACE` = `falha`
  (padrão), `sempre` ou `nunca`.

## [3.15.1] - 2026-10-27

### Corrigido

- **Automação e inspetor sem árvore num aparelho físico com o driver do
  Maestro esquecido.** O UiAutomation do Android aceita um cliente por vez: com
  o `dev.mobile.maestro.test` ainda rodando no aparelho, o `uiautomator dump`
  morria com 137, o motor tomava o aparelho por "só lê pelo Appium" e o flow
  recusava pedindo uma sessão que esbarraria no mesmo bloqueio. Agora o motor
  identifica a instrumentação que ocupa o aparelho e diz o comando que o libera
  (`adb -s <serial> shell am force-stop dev.mobile.maestro`), sem memorizar o
  Appium nem esperar por ele. Visto num moto g55 com Android 14.
- **Appium não subia de dentro do app.** Aberto pelo Finder, o app herda um
  PATH sem o Homebrew, e o `appium` morria com "env: node: No such file or
  directory". O servidor agora sobe com a pasta do `appium` (onde o `node`
  mora) no PATH e com `ANDROID_HOME` apontando para o SDK padrão quando ele
  não vem do ambiente.

## [3.15.0] - 2026-10-27

### Adicionado

- **Exportar Flow do Maestro…** na paleta, nos menus Automação e Arquivo e na
  Estrutura do Fluxo. Os passos gravados viram um `.yaml` em Documentos › Mo
  baile › flows, revelado no Finder. O texto digitado não vai para o arquivo:
  vira `${VARIAVEL}`, e o status diz quais variáveis o flow pede em `env`.

### Mudado

- **Rodar Automação (⌘R) reproduz os passos pelo localizador no Android.**
  Antes o toque ia para a coordenada gravada, com espera fixa: bastava a lista
  rolar um pouco para o passo tocar outro item e terminar como "sucesso". Agora
  cada passo é procurado pelo localizador gravado, com as esperas do Maestro.
  Passo sem localizador estável (coordenada, toque em área vazia, elemento só
  com a classe) toca o ponto gravado e diz isso no log. O texto digitado fica
  só em memória. O iOS segue no runner de coordenadas por enquanto, e
  `MOBAILE_FLOW_RUNNER=coordinates` volta ao comportamento antigo no Android.
  O `flow.run` aceita `runner` e devolve `runner`, com `script` só no runner de
  coordenadas (contrato aditivo).
- **Flows no Android de 2 a 3 vezes mais rápidos.** O flow de exemplo
  (13 comandos) caiu de 70 s para 29–34 s, e para 21–23 s com uma sessão do
  Appium aberta. O runner reaproveita a tela que acabou de assentar até a
  próxima ação. Com o `uiautomator dump`, que já espera a tela ficar ociosa, uma
  leitura basta quando a tela mudou. E a sessão UiAutomator2 do Appium, quando
  aberta, é usada para ler a tela.

### Corrigido

- **O inspetor do espelho e o flow não disputam mais o dump.** O arquivo remoto
  era o mesmo, e um apagava o do outro. O aparelho passava a usar o Appium para
  sempre, até no emulador. Agora o dump tem trava por aparelho, a árvore lida no
  flow vira a do inspetor, e só o SIGKILL do `uiautomator dump` faz o aparelho
  usar o Appium.
- **Gravar um toque em área vazia no modo automático** gerava um localizador
  de texto `pos_x_y` que nunca casava na reprodução. Agora grava a coordenada.
- **Aparelho que só lê a tela pelo Appium e está sem sessão** é recusado antes
  de o flow começar, com o que fazer. Antes, o flow falhava em 17 s dizendo só
  que não leu a tela.

## [3.14.2] - 2026-10-27

### Corrigido

- **Empacotamento da release 3.14.1 abortado por teste instável.** O
  `testCancelarATarefaMandaCancelRequest` cancelava a chamada 200 ms depois
  de começá-la. No runner lento da release, o pedido ainda não tinha saído
  quando veio o cancelamento, e aí o cliente não manda `$/cancelRequest` (não
  há o que cancelar), como deve. O motor falso agora registra que recebeu o
  pedido, e o teste só cancela depois disso. A 3.14.1 não ganhou binário; a
  3.14.2 tem o mesmo app.

## [3.14.1] - 2026-10-27

### Corrigido

- **CI da main vermelho no teste de desempenho da auditoria.** O limite era
  de 1 s absoluto: a auditoria leva 0,07 s num M4 Pro, mas passou de 1 s no
  runner do CI com cobertura. Agora o limite é medido em passadas simples pelo
  log, cronometradas na mesma máquina (teto de 400; a auditoria custa umas 60,
  e a regressão para a varredura por variação, umas 1.200).
- **Seções repetidas no CHANGELOG.** A 3.5.0, a 3.13.0 e a 3.14.0 tinham, além
  da seção escrita, a seção vazia que o `bump` cria. As vazias saíram.

### Interno

- `tools/version.py check` (e com ele o `make check` e o `pre-push`) recusa
  seção de versão repetida e item vazio no CHANGELOG.

## [3.14.0] - 2026-10-27

### Mudado

- **O app sempre abre no Início.** Antes ia direto para Page Objects quando
  havia aparelho conectado.
- **Hierarquia fechada até você pedir.** O inspector (hierarquia e atributos)
  começa oculto e só abre pelo botão da toolbar, por ⌥⌘I, por ⌘F (Buscar na
  Hierarquia) ou por Mostrar Todos os Painéis. Sair do Modo Zen devolve o
  inspector como estava, em vez de abri-lo.

### Adicionado

- **Botão para esconder o telefone.** A toolbar ganhou o botão Ocultar ou
  Mostrar Espelho (⌥1), ao lado do botão do inspector. O ícone fica riscado
  quando o espelho está oculto. Sem aparelho, ou nas áreas sem espelho
  (Início, Ambiente, Relatório), o botão e o comando ficam desabilitados e
  dizem por quê.

## [3.13.0] - 2026-10-26

### Mudado

- **Liquid Glass de verdade no macOS 26** ([ADR 0006](docs/adr/0006-liquid-glass-real.md)).
  O vidro do app agora é o do sistema (`glassEffect`), com papéis fechados
  em `Views/DesignSystem/Glass.swift`:
  - a paleta de comandos (⇧⌘P) é um painel de vidro, que se forma ao abrir;
  - a cápsula do Ambiente na Início é um controle de vidro interativo;
  - o trilho do splash é vidro transparente sobre o céu.
  No macOS 14 e 15 cada papel cai no material ou no preenchimento de antes.
- **Rodar com estilo próprio.** Vidro tingido com o destaque da paleta e
  rótulo na cor `onAccent`, fora da cápsula compartilhada da toolbar.
  Desabilitado ou com a janela inativa, fica neutro.
- **Toolbar e barra lateral.** O título da seção perdeu a cápsula de vidro,
  porque é texto da janela e não controle. O rodapé da barra lateral (Ambiente
  e aparelho) usa `safeAreaBar`, e a lista rola por baixo com o efeito de borda
  do sistema.
- **Reduzir transparência.** Todo vidro do app vira superfície opaca do tema,
  com borda. **Aumentar contraste:** os controles de preenchimento ganham
  borda.
- O design system web ganhou os papéis do vidro (`.mb-glass--flutuante`,
  `--capsula`, `--midia`), os tokens `--glass-clear-*` e
  `--glass-capsule-tint`, e o cartão `guidelines/materials-roles.html`.

### Corrigido

- **Rodar ilegível na paleta Costes.** O `.borderedProminent` e o
  `.glassProminent` desenham o rótulo branco: sobre o dourado dava 2,1:1.
- **Rótulo sobre o destaque com Aumentar contraste no escuro.** Na Praia
  escura, o branco sobre `#D9567F` dava 3,8:1. O `onAccent` passou para o
  marinho `#141543`, que dá 4,6:1.

### Interno

- `WindowSnapshotTests` não cai mais no `cacheDisplay`, que desenhava a janela
  sem o vidro e sem avisar.
- O catálogo ganhou as cenas 11c (Costes), 11d (vidro nas 12 aparências), 11e
  (recuo com `MOBAILE_SEM_VIDRO=1`), 12 (paleta de comandos) e 13 (Reduzir
  transparência).
- `MOBAILE_CENA=<prefixo>` refaz só algumas cenas, e o `catalogo.json` lista
  as capturas feitas com o app inativo.
- `GlassTests` (11 testes) cobre:
  - papel → superfície, o recuo, Reduzir transparência e o contraste do
    rótulo do Rodar nas 22 variantes de tema;
  - o splash sem tema no ambiente;
  - guardas de fonte: API do macOS 26 só no design system e na toolbar, e
    nada de vidro dentro de barra lateral, popovers e sheets.
- Pesquisa em [`docs/research/liquid-glass-macos26.md`](docs/research/liquid-glass-macos26.md).

## [3.12.0] - 2026-10-26

### Adicionado

- **Andamento do fluxo de verdade.** A barra e o destaque do passo avançam a
  cada passo, no runner dos passos gravados e no flow do Maestro (que mostra
  `i/total` dos comandos do YAML). Antes, só a linha de falha mexia na barra.
  Notificação nova `flow.step` `{index, total}`, aditiva (`PROTOCOL_VERSION`
  continua 2).
- **Log do motor em arquivo.** `~/Library/Logs/Mo baile/engine.log` (0600, pasta
  0700, 1 MB × 3), com URLs redigidas e sem texto digitado; o despejo de queda
  nativa vai para `engine-faults.log`. Aberto pelo Finder, o app não perde mais
  o que o motor disse. `engine.hello` e `engine.info` trazem `log_path`, e a
  mensagem de queda do motor cita o arquivo. O ciclo de vida do motor (subiu,
  caiu, parado) aparece no Console.app em `com.qa.mobaile`, categoria `engine`.

### Mudado

- **Parar o fluxo não é mais falha.** `flow.finished` ganha `cancelled`; a
  execução parada volta a "Pronto" com a linha `STOP` no log, em vez de "FAIL".
- O log bruto do CFNetwork (iPhone em Debug) e o do Appium foram para a mesma
  pasta de logs, só para o dono.
- A primeira abertura depois de atualizar demora um pouco mais: o Python
  recompila o cache, agora fora do app.

### Corrigido

- **O Appium que o Mo baile sobe escutava em toda a rede.** O padrão do Appium
  é `0.0.0.0`, sem autenticação: qualquer máquina da mesma rede podia comandar o
  aparelho conectado. Agora sobe com `--address 127.0.0.1` e a porta da
  `APPIUM_URL`; com `APPIUM_URL` fora do loopback (ou porta 0), o motor não
  sobe um Appium próprio e não espera mais 45 s à toa.
- **A assinatura do app quebrava no primeiro uso.** O Python gravava
  `__pycache__` dentro do bundle (inclusive no handshake do `verify-native`) e o
  `codesign --verify` acusava selo inválido. O bytecode vai para
  `~/Library/Caches/Mo baile/pycache`, e o `verify-native` confere o selo antes
  e depois do handshake.
- **Texto sensível em disco e em log.** `Set-Cookie` e `Authorization` na forma
  de dicionário do CFNetwork passam a ser mascarados no log bruto (mesmo com
  `MOBAILE_REDACT=0`); script de fluxo órfão (que embute o texto digitado) é
  apagado depois de 10 minutos; timeout do `adb input text` não leva mais o
  texto ao log; falha de flow do Maestro não repete o valor de `${VAR}`.
- **A escuta de Analytics não morre mais em silêncio.** Uma linha JSON que não
  é objeto, ou um byte fora de UTF-8, matava a thread de leitura e a escuta
  ficava muda com a flag ligada. A tabela de eventos e o log da execução ganham
  teto (1000 eventos, 5000 linhas).

## [3.11.0] - 2026-10-24

### Adicionado

- **Tela Início nova.** Virou boas-vindas do dia a dia: saudação, cápsula
  com o estado do ambiente, o aparelho (lista de simuladores, emuladores e
  aparelhos com Iniciar ou Usar Este; com aparelho conectado, a miniatura,
  as ações e o que está ligado agora), as quatro áreas com o atalho,
  "Continuar de onde parou" e as novidades da versão. Pendência de ambiente
  só aparece onde atrapalha, na linha do alvo que ela limita ("Só espelho:
  falta o Appium…"), com "Resolver…" levando ao cartão certo.
- **Primeira vez em três passos.** Numa máquina sem plataforma pronta, a
  Início mostra motor, escolha da plataforma (com o que já foi achado e a
  sugerida em destaque, e "Preparar Android…"/"Preparar iOS…") e conectar um
  aparelho. Troca sozinha para o dia a dia quando a primeira plataforma fica
  pronta.
- **Tela Ambiente (⌘5).** Todo o diagnóstico que estava na Início: resumo por
  grupo, cada pendência com o comando, "Instalar no Terminal…" e "Copiar
  Comando", a tabela do que funciona em cada área por plataforma e os
  componentes por grupo. Fica fixa no rodapé da barra lateral, com a contagem
  do que falta; a Início perdeu a contagem.
- **Recentes locais.** Page Object salvo, flow do Maestro exportado ou rodado
  e auditoria do Relatório entram em "Continuar de onde parou" (até 20, dos
  últimos 30 dias, em `~/Library/Application Support/Mo baile/recentes.json`).
  Clicar reabre na área certa; item cujo arquivo sumiu sai da lista.
- **"Rodar Flow…"** no cartão do aparelho roda um `.yaml` do Maestro pelo
  runner do motor, sem rede.
- Métodos `home.summary` e `home.forget_recent` e a notificação
  `home.changed` (aditivos; `PROTOCOL_VERSION` continua 2). O CHANGELOG passa
  a ir dentro do app, para as novidades.
- Especificação e maquetes em `docs/design/home/`.

## [3.10.0] - 2026-10-23

### Adicionado

- **Tela Início.** Primeiro item da barra lateral, acima do Workspace: mostra
  o que está pronto e o que falta instalar nesta máquina, por área do app
  (espelho, hierarquia, Page Objects, Rede, Analytics, Relatório), com o
  próximo passo e "Instalar no Terminal…" quando um script resolve. A
  checagem é barata e se repete quando o app volta ao primeiro plano. Método
  novo `setup.check` (aditivo; `PROTOCOL_VERSION` continua 2).
- **Instalação numa máquina zerada.** `docs/INSTALACAO.md` lista o que o Mac
  e o Windows precisam por recurso. Scripts `tools/setup/instalar-mac.sh` e
  `tools/setup/instalar-windows.ps1`, e o mesmo diagnóstico no terminal com
  `python3 -m mobaile.services.setup`. No Windows, o caminho é a interface
  Tkinter, só com Android.
- **Flows no formato do Maestro, rodando local.** O motor lê, confere,
  exporta e roda flows YAML do Maestro pelo próprio runner, sem rede
  (`flow.maestro_check`, `flow.maestro_export`, `flow.maestro_run`). Também
  entram um lançador offline do Maestro (`tools/maestro_offline/`, sem
  telemetria nem login) e o agente `maestro-automacao`. O estudo está em
  `docs/research/maestro-modelo-de-automacao.md`. PyYAML é opcional (extra
  `maestro`): sem ele, só esses métodos recusam.
- `tools/create_local_signing_identity.sh` cria a identidade "Mo baile Local"
  no Keychain. Com ela, o empacotamento assina sempre com a mesma identidade,
  e as permissões dadas ao app (como a pasta Documentos) valem entre builds.

### Mudado

- **Toolbar só com a escolha do aparelho.** O seletor "Repassar toque |
  Gravar passo" saiu: todo clique no espelho toca no aparelho e grava o
  passo. Saíram também os itens equivalentes do menu Dispositivo e da paleta
  de comandos.

### Corrigido

- **O app não pede mais acesso à pasta Documentos ao abrir.** Um `.pth` de
  instalação editável no Python do sistema apontava para uma pasta em
  `~/Documents`, e o macOS pedia acesso toda vez que o motor subia. O motor e
  a sonda do Python agora sobem com `python3 -S`, e só o site-packages entra
  no caminho, sem seguir `.pth` (`mobaile/_site.py`).
- **Auditoria de log grande não expira mais.** Um log de Analytics perto do
  limite de 64 MB levava 78 s e estourava o timeout de 60 s do
  `report.audit`. Agora leva cerca de 2 s; um log de 17 MB caiu de 10 s para
  0,6 s, e o export ficou 15% mais rápido. O resultado é o mesmo, conferido
  contra a versão anterior. Medição em `docs/DESEMPENHO_RELATORIO.md`
  (`tools/bench_report.py`).
- **Parâmetro numérico inválido no RPC vira `invalid_input`.** `limit`
  negativo devolvia o histórico errado. Texto, `NaN` e `Infinity` em `limit`,
  `poll_interval`, `fps`, `max_width`, `quality`, `max_size`, `step_num`,
  `before_s`, `after_s` e nas coordenadas viravam erro interno ou passavam
  adiante. As faixas estão em `docs/PROTOCOLO_RPC.md`.

## [3.9.0] - 2026-10-23

### Adicionado

- **Período do log no cabeçalho do relatório.** Ao lado da plataforma, em
  destaque, o HTML exportado mostra a data e a hora do primeiro ao último
  evento do log auditado, com a duração: "Log 08/10 10:00:00 até 10:06:00 ·
  6 min". A data aparece quando o log a tem (o logcat traz dia e mês; o log
  do iOS, o ano também) e só se repete no fim se o dia mudou. O Markdown
  ganhou a linha "Período do log".

## [3.8.0] - 2026-10-23

### Adicionado

- **Relatório HTML interativo com a identidade do Mo baile.** O
  `relatorio.html` do Exportar agora é a aba Relatório fora do app: toolbar
  de vidro com o ícone, barra lateral com as seções da spec, anel de
  conformidade, filtro igual ao do app (Todas, Pedem Ação, Divergentes, Não
  Disparadas, OK, Fora da Spec), busca, cards com o print ampliável e a
  tabela Parâmetro · Obtido · Esperado por fluxo, o "Bloco" com Copiar,
  visão em tabela ordenável e "Fora da spec" em tabelas. Segue o claro e o
  escuro do sistema (com seletor), Aumentar contraste, Reduzir movimento e
  Reduzir transparência. Rodapé em letras miúdas: "Gerado pelo Mo baile".
- O design system inteiro vai embutido no HTML (tokens, vidro, molas e
  componentes `.mb-*`), copiado de `docs/design/design-system` por
  `tools/sync_report_assets.py`; um teste falha se a cópia ficar para trás.
- Animações com Motion 13.5.1 (MIT, embutido, sem internet) nas molas do
  design system. Toda animação termina em até 1,5 s, e sem JavaScript ou na
  impressão o conteúdo aparece inteiro.

### Segurança

- O HTML exportado tem política de conteúdo: nenhuma requisição de rede e só
  os três scripts embutidos rodam, autorizados pelo hash. Texto da spec e do
  log continua sempre escapado.

## [3.7.0] - 2026-10-22

### Adicionado

- **Copiar Bug no Relatório.** Numa validação divergente ou não disparada, o
  botão "Copiar Bug" do painel Validação (ou o menu de contexto da linha)
  copia o bug no modelo de bug: Resultado Obtido com obtido × esperado de
  cada parâmetro que diverge (ou o esperado, no não disparado), passos para
  reproduzir com fluxo, tela e ação, anexos e a tag `automacao`. Usuário,
  base e versão ficam em branco para preencher. Vão junto duas imagens: o
  painel Validação desenhado em claro e o print do card do Figma. O clipboard
  leva RTFD, HTML com as imagens embutidas e texto puro, e cada destino usa o
  que entende. "Copiar Imagens do Bug" põe só as duas imagens lado a lado.
- **Editar o card da spec no app.** O botão "Editar" do inspector abre um
  formulário com seção, título, evento, parâmetros, variações e observação.
  Salvar (⌘S) grava no `.json` da spec e audita de novo, mantendo a linha
  escolhida. Só esses campos mudam: o print, `por_fluxo`,
  `params_por_fluxo`, observação por fluxo e chaves desconhecidas ficam como
  estavam. A spec inteira é validada antes, e o arquivo é trocado de uma vez.
- Métodos `report.card` e `report.card_update`, e o campo `expected` em cada
  resultado de `report.audit` (o que a variação espera, com o fluxo
  aplicado). Tudo aditivo: `PROTOCOL_VERSION` continua 2.

## [3.6.2] - 2026-10-22

### Corrigido

- **A janela principal não aparece mais atrás do splash.** A cena `Window`
  abria a janela junto com o app, e o splash de abertura ficava por cima com a
  tela inteira já desenhada no fundo. A janela continua sendo criada na
  abertura (é ela que sobe o motor), mas nasce transparente e aparece com o
  mesmo esmaecer da saída do splash. Janela › Mostrar Splash não esconde nada.
  Coberto em `SplashTimingTests`.

## [3.6.1] - 2026-10-22

Layout em monitores pequenos. A janela declarava 980 × 600 pt de mínimo, mas
pedia de verdade 1.743 pt de largura no Relatório com uma auditoria aberta
(mais que a tela de um MacBook Air), 1.337 a 1.357 pt nas outras áreas e 838 pt
de altura com uma spec aberta. Num monitor menor, o conteúdo era cortado nas
bordas.

### Corrigido

- **Inspector próprio.** O `.inspector` aninhado na `NavigationSplitView`
  media as colunas pela largura ideal e contava a barra lateral em dobro. O
  inspector virou um painel da área, com divisória arrastável e a largura
  guardada por janela; o botão de mostrar e ocultar foi para o fim da toolbar.
- **Tabela e detalhe sem `VSplitView`** em Rede, Analytics e Relatório: o
  NSSplitView aninhado somava largura à janela e não repassava o mínimo do
  conteúdo. Agora é uma divisória própria (`VerticalSplit`), também arrastável.
- **Request | Response e Validação | Bloco viram abas** quando a coluna fica
  estreita (`AdaptivePair`). Lado a lado, Rede pedia 564 pt para um workspace
  que declarava 360, e o excesso empurrava o espelho para baixo da barra
  lateral e o inspector para fora da janela.
- **Espelho e inspector cedem até o mínimo** antes de a área transbordar
  (`layoutPriority`); com folga, voltam à largura arrastada.
- **Resumo do Relatório quebra linha** no estreito: a origem sobe para a linha
  da conformidade e as contagens descem para a seguinte.

Mínimos medidos com barra lateral e inspector abertos: Page Objects 1.090 ×
565, Rede e Analytics 1.070 × 552, Relatório 949 × 548 (com auditoria) e 909 ×
361 (vazio). `ToolbarLayoutTests` passa a medir as áreas com conteúdo, com teto
de 1.100 × 600, e confere que o conteúdo do workspace e do inspector cabe no
mínimo declarado. `WindowSnapshotTests.testTelasPequenas` fotografa todas as
áreas em 980 × 600 e 1.280 × 720.

## [3.6.0] - 2026-10-15

Rodada 2 do orquestrador: cinco funcionalidades escolhidas na mesa de
propostas (F3, F11, F8, F12, F5), com o contrato escrito antes do código em
[docs/melhorias/2026-10-15/CONTRATO.md](docs/melhorias/2026-10-15/CONTRATO.md).
`PROTOCOL_VERSION` continua 2: tudo é aditivo e está em
[docs/PROTOCOLO_RPC.md](docs/PROTOCOLO_RPC.md).

### Adicionado

- **Digitação no iOS dentro do fluxo (F3).** O passo de digitação toca no
  campo e envia o texto por `/wda/keys`; antes virava só um toque e era dado
  como sucesso. Sem texto gravado, falha, como no Android. O texto nunca vai
  para o `flow.log`.
- **Espelho em JPEG e MJPEG do WebDriverAgent (F11).** `stream.frame` sai com
  `format` (`jpeg` por padrão) e `image_base64`; `png_base64` continua quando
  o formato é PNG. `stream.start` aceita `format` e `quality`. No iOS, com o
  MJPEG do WDA no ar (`WDA_MJPEG_PORT`, padrão 9100), o JPEG é repassado sem
  reencodar. Medido em `tools/bench_frame.py` (900×2000, mediana de 20): PNG
  20,7 ms e 1,97 MB; JPEG 2,2 ms e 86 KB.
- **"Por que não vejo tráfego?" (F8).** Método `proxy.diagnose` e botão na
  Rede, na paleta e no menu Editar: o motor olha o proxy, o aparelho e o
  histórico e diz a causa provável com o passo de correção (proxy parado,
  aparelho sem proxy, app que ignora o proxy, só túneis HTTPS, pinning,
  sessão iOS, App em Debug sem eventos).
- **Busca com tokens, escopo e colunas lembradas (F12).** `status:4xx`,
  `metodo:POST`, `host:`, `tipo:json` na Rede; `evento:`, `param:chave=valor`,
  `origem:` em Analytics, com sugestões no campo de busca. Escopo Todos · API ·
  Mídia · Erros · Lentas acima da tabela de Rede. Largura, ordem e
  visibilidade das colunas de Rede e Analytics sobrevivem ao reabrir.
- **Linha do tempo correlacionada (F5).** Cada passo gravado ganha
  `recorded_at`; `session.correlate` devolve as requisições e os eventos de
  analytics na janela do passo (1 s antes, 4 s depois ou até o passo
  seguinte). Selecionar um passo na barra lateral, ou "Ver na Rede" / "Ver em
  Analytics" no menu dele, filtra as duas tabelas pela janela, com o chip
  "Passo N · elemento · requisições · eventos" e "Mostrar tudo". A atribuição
  é por tempo (`probable`), não causal.

### Alterado

- `screen.capture` continua em PNG: é a captura do OCR e do Relatório.
- Os quadros do espelho deixam de ser comparáveis byte a byte entre versões
  da libjpeg; a fixture `notif_stream.frame` é gerada em PNG e conferida por
  pixel.

### Limites

- Nada desta rodada foi exercitado com aparelho real: WDA, adb, simctl e o
  MJPEG foram falsos nos testes. O roteiro manual está em
  `docs/melhorias/2026-10-15/COMO-TESTAR.md`.
- A correlação não corrige relógio do aparelho porque não precisa: todos os
  carimbos são do Mac na recepção; a latência do `logcat` (sub-segundo) é o
  único desvio.

## [3.5.2] - 2026-10-14

Correções de comportamento da auditoria orquestrada de 14/10: o que o motor
deixava para trás quando algo falhava, e o que ele entregava errado. O esquema
do contrato RPC não muda (`PROTOCOL_VERSION` 2, fixtures iguais); três
comportamentos observáveis mudam e estão anotados em `docs/PROTOCOLO_RPC.md`
(`device.changed`, `devices.watch_start`, `passive.start` no iOS). O relatório
completo, com a revisão independente e a auditoria, está em
`docs/melhorias/2026-10-14/`.

### Corrigido

- **Aparelho escolhido não volta ao primeiro (M1).** Com emulador e aparelho
  físico conectados, escolher o segundo era desfeito na varredura seguinte e
  ainda religava o espelho. O vigia passa a saber qual é o alvo da sessão.
- **Escuta passiva e analytics não morrem em silêncio (M5).** Um `dumpsys`
  lento, um toque que falha, o Python do app sem Quartz e o `logcat` que morre
  com o cabo deixavam a tela dizendo "Gravando"/"Ligado" sem ouvir nada.
- **O proxy do aparelho volta ao que era (M2).** `http_proxy` e
  `captive_portal_mode` anteriores são restaurados, e um desmonte que não se
  confirma (cabo solto) é retentado uma vez quando o aparelho reaparece (mesmo
  com a sessão em iOS) e ao encerrar. `global_http_proxy_*` não é guardado.
- **Seletor "único" é único de verdade (M7).** O candidato por texto gravava o
  xpath do `resource-id`, que casava com todos os elementos de mesmo id; o
  xpath contava `matches` fixo em 1. Um botão com "campo" no rótulo não vira
  mais passo de digitação.
- **Sessão WDA/Appium caduca é reaberta (M6).** O id em cache nunca expirava, e
  todo toque falhava até reiniciar o motor.
- **cURL e código gerado escapam o que vem do tráfego (M12).** Método, URL e
  nome de header entravam sem escape no cURL copiado, e o caminho da requisição
  no literal Python da asserção de contrato.

### Alterado

- O candidato `xpath` do ranking de localizadores conta os elementos que ele
  realmente casa. Sem texto nem id único, o modo automático passa a escolher
  coordenada com mais frequência, que é o que o ranking já devia dizer.
- O desmonte do proxy (`teardown_reverse_proxy`) devolve `False` quando o
  aparelho não confirma.
- `IOSPassiveListener.start` levanta `AdapterError` sem Quartz, em vez de
  responder `listening: true`. O app Tkinter legado mostra o motivo e desmarca
  o modo passivo, em vez de quebrar.
- A classificação de passo de digitação vale pela classe do elemento
  (EditText, TextField, SearchView, AutoCompleteTextView), pelo prefixo `CAMPO`
  do nome, ou por `campo` no id de um componente sem tipo conhecido.

## [3.5.1] - 2026-10-12

CI do GitHub de volta ao verde. As falhas já existiam desde a 3.3, só
apareciam no GitHub e travaram o Release da 3.5.0.

### Corrigido

- Front nativo e Release rodam no `macos-26` (Xcode 26). O `macos-14` traz
  Swift 5.10 e não compila o código em Swift 6.2.
- A conferência das fixtures compara os PNGs pelos pixels, não pelos bytes.
  A compressão muda com a versão do Pillow e do zlib e acusava fixture
  desatualizada sem ela estar.
- O teste de `scrcpy.start` sem aparelho não depende mais de o `scrcpy` estar
  instalado na máquina.

## [3.5.0] - 2026-10-11

Fluidez, correções da auditoria orquestrada de 11/10 e preparação para open
source. Detalhes da paleta em [docs/design/FLUIDEZ_3.5.md](docs/design/FLUIDEZ_3.5.md).

### Adicionado

- **Paleta de comandos (⇧⌘P):** qualquer ação do app pelo teclado, com busca
  aproximada sem acento, sinônimos, atalho visível, recentes no topo e motivo
  quando a ação não está disponível. Menus e paleta leem o mesmo registro.
- **Faixa "Motor parado"** com o botão Reiniciar Motor e anúncio ao VoiceOver.
- **Próximo passo** em destaque no estado sem aparelho.
- Licença MIT, CONTRIBUTING, CODE_OF_CONDUCT, SECURITY, templates de issue e
  PR, Dependabot e workflow de release que publica o app zipado com SHA-256
  ([docs/RELEASE.md](docs/RELEASE.md)).

### Mudado

- O app escolhe o primeiro Python 3.10+ com as dependências do motor e, sem
  nenhum, diz o que instalar. O `verify-native` segue a mesma regra.
- Empacotamento em staging com troca atômica, recusa com o app aberto e grava
  o commit no Info.plist; o `verify-native` confere commit e assinatura.
- `make check` falha com fixtures do contrato desatualizadas.
- Contraste do texto terciário ≥ 4,5:1 em todos os temas; barra de status com
  nomes por extenso e 11 pt; textos do diagnóstico com acento e plural.
- Chave padrão do Page Object passa a `minha_tela_objs`.
- App Tk congelado ([ADR 0005](docs/adr/0005-app-tk-congelado.md)); docs
  históricos em `docs/historico/`.
- Componentes novos da 3.5 (paleta, faixa do motor, cartão de próximo passo)
  seguem o contrato de componente: `#Preview`, variantes em enum, tokens,
  Reduzir movimento e doc com Acessibilidade em
  [docs/design/componentes/](docs/design/componentes/README.md).
- Dados de exemplo neutros: app de teste "DemoApp" (`com.example.demoapp`),
  `cadastro_demo` e UDID sintético nos testes.

### Corrigido

- Código gerado: valor vindo da tela entra só como string (antes, um texto com
  aspas podia virar código no Page Object).
- `analytics.stop` desliga o debug do Firebase no aparelho; fila de eventos
  com limite.
- Proxy desfeito no aparelho em que foi ligado, inclusive ao trocar de aparelho.
- `codegen.save` só grava dentro da pasta de trabalho.
- Log bruto do iPhone com URL redigida e arquivos só com o dono.
- Cursor da divisória não fica preso; buscar na hierarquia não age com o
  inspector fora da janela.
- Paleta: teclas só agem na janela dela e sem modal; foco preso na paleta e
  devolvido ao fechar; linhas executam pelo VoiceOver.
- Reiniciar Motor duas vezes não deixa motor órfão; a escolha do Python roda
  fora da thread principal, não guarda falha em cache e mata a sonda que trava.

### Removido

- `web_app.py`, que executava `main.py` recebido por upload sem autenticação.

## [3.4.0] - 2026-10-09

P1 de interface da [revisão de produto](docs/MELHORIAS_2026-10-09.md): D3 e D4.

### Mudado

- **Inspector contextual (D3):** sem aparelho, em Page Objects, Rede e
  Analytics, o inspector sai da janela em vez de repetir o "Conecte um
  aparelho" do estado vazio, e volta ao conectar. A escolha manual é mantida:
  quem fechou o inspector continua com ele fechado. No Relatório ele fica,
  porque mostra o card do Figma. O botão e o ⌥⌘I ficam desabilitados enquanto
  o inspector está fora da janela.
- **Barra de status por plataforma (D4):** no iOS a barra mostra WDA, proxy
  e FA; no Android, ADB, proxy e FA. O serviço da outra plataforma vai para o
  tooltip.

## [3.3.1] - 2026-10-09

Os P0 de interface da [revisão de produto](docs/MELHORIAS_2026-10-09.md):
D1, D2 e Q4.

### Corrigido

- **A janela cabe num MacBook (D1):** com barra lateral e inspector abertos, a
  largura mínima caiu de 1.885 para 1.357 pt em Page Objects, de 1.865 para
  1.337 em Rede e Analytics, e ficou em 1.176 no Relatório. Antes, numa
  janela menor que isso, o conteúdo era desenhado na largura mínima e cortado
  nas bordas, e a barra lateral e o inspector sumiam. O `HSplitView` entre
  espelho e workspace virou um `HStack` com divisória arrastável própria, e a
  largura do espelho fica guardada por janela. O espelho cede até o mínimo antes
  de a janela crescer.
- **Rodar visível (D2):** desabilitado ou com a janela inativa, o botão usa o
  estilo padrão. A cápsula tingida sem tom deixava o play branco sobre fundo
  claro.

### Testes

- `ToolbarLayoutTests.testJanelaCabeNumMacBookEmTodasAsAreas` (Q4) mede a
  largura mínima nas quatro áreas com barra lateral e inspector. O teto é
  1.440 pt, a tela do MacBook Air de 13".

## [3.3.0] - 2026-10-09

Rodada de melhorias de 09/10: três pedidas, os defeitos que o catálogo de telas
novo mostrou e a revisão de produto em
[docs/MELHORIAS_2026-10-09.md](docs/MELHORIAS_2026-10-09.md).

### Adicionado

- **App em Debug no Android:** tráfego HTTPS do app em debug sem proxy nem
  certificado, lido do logcat (log do `HttpLoggingInterceptor` do OkHttp).
  Funciona com o debugger do Android Studio conectado. É a mesma ação do
  "iPhone em Debug" ([ADR 0004](docs/adr/0004-https-sem-proxy-android.md)).
- Catálogo de telas da 3.x em `docs/design/telas/`: 29 telas e estados em
  claro e escuro, PDF e folha de contato, gerados por
  `WindowSnapshotTests.testCatalogoDeTelas` e `tools/catalogo_telas.py`. O
  catálogo da 2.x foi para `docs/design/telas/arquivo-2.x/`.

### Mudado

- **Busca em tudo:** a busca da toolbar procura em qualquer dado capturado. Na
  Rede: URL, query, headers (nome e valor), corpos e erro. No Analytics: nome,
  parâmetros (chave e valor), origem e log bruto. No Relatório: evento,
  variação, divergência e parâmetros do disparo. Cada palavra precisa
  aparecer em algum campo, sem diferenciar maiúsculas nem acentos.
- **Splash que espera o app:** fica até o motor responder e a primeira
  varredura de aparelhos e do ambiente terminar, com a fase escrita na tela
  ("Iniciando o motor…", "Procurando aparelhos e simuladores…"), mínimo de
  2,5 s e teto de 12 s. Se o motor falhar, sai para o erro aparecer na janela.
- A barra de status cede espaço em largura estreita (só ícones dos serviços,
  métricas curtas) em vez de impor 690 pt à janela.
- `netlog.start` escolhe a fonte pela plataforma da sessão e devolve `source`.

### Corrigido

- O corpo JSON da Rede mostrava `28.399999999999999` no lugar de `28.4` e
  reordenava as chaves. Agora a indentação é feita sobre o texto original.
- O popover de Correlação mostrava `AutomationStep(stepNum: …)`. Agora mostra a
  frase do passo e o locator.
- "1 aprovados" no rodapé da execução.
- O passo por coordenada aparecia como "click position" (valor interno). Agora
  é "toque em x, y".

## [3.2.0] - 2026-10-08

Aba **Relatório**: a auditoria de tagueamento do `tag_audit` (projeto
bold-kepler) agora roda dentro do Mo baile, no motor. Decisões em
[ADR 0003](docs/adr/0003-relatorio-tagueamento.md); anatomia da tela em
[docs/design/relatorio.md](docs/design/relatorio.md).

### Adicionado

- Relatório na barra lateral (⌘4), sem precisar de aparelho: abre a
  spec-modelo dos cards do Figma, audita os eventos que a escuta de Analytics
  capturou nesta sessão ou um log exportado (`log_obtido.json`, Logcat em
  texto) e mostra a conformidade, uma linha por variação (card × fluxo ×
  variação) e, para cada uma, o parâmetro obtido e o esperado, o bloco com ✓/✗
  e o disparo avaliado. O inspector mostra o card do Figma da linha.
- Recortes: Pedem Ação, Divergentes, Não Disparadas, OK e Fora da Spec
  (eventos dos fluxos que nenhum card cobre, e alertas de `app_exception` e
  `error_view`). A busca da toolbar (⌘F) filtra a tabela.
- Exportar grava o board Excalidraw, o HTML, o Markdown e o TSV em
  Documentos › Mo baile › Relatórios, ou na pasta escolhida. Copiar põe o TSV
  (Google Planilhas) ou o Markdown (PR, Jira) na área de transferência.
- Importar Prints do Figma: o OCR do macOS (Vision, local) lê os cards e grava
  o rascunho da spec, sem sobrescrever spec existente, com a lista do que
  conferir em cada card.
- Arquivo › Abrir Spec de Tagueamento… (⌘O), Importar Prints do Figma… e
  Exportar Relatório….
- Contrato: `report.spec`, `report.audit`, `report.export` e `report.import`,
  numa fila própria (`report`), com progresso. O relatório não espera nem
  segura o aparelho.
- Fluxo 5 do harness de QA (relatório de ponta a ponta, 26 verificações).

### Mudado

- Em relação ao `tag_audit`: regex inválida na spec é recusada ao abrir (antes
  quebrava a auditoria no meio); o board sai determinístico (ids por contador,
  não `uuid4`); spec, log e pastas passam por validação de caminho e de
  tamanho antes de abrir. As regras de casamento são as mesmas: Markdown, TSV e
  HTML saem idênticos aos do `tag_audit` para os mesmos arquivos.

### Fora desta versão

- O pipeline antigo `run` do `tag_audit`, a sincronização com o WebKit de
  um app de terceiro e a saída com código 2 para CI (ver ADR 0003).

## [3.1.0] - 2026-10-08

### Adicionado

- Ajustes › Paletas: galeria com nove paletas alternativas inspiradas em
  designers de interiores (`docs/design/paletas/`). São quatro claras (Sálvia
  & Palha, Azulejo/Sig Bergamin, Hampshire/Dorothy Draper, Veludo
  Rosé/India Mahdavi), quatro escuras (Terracota/Kelly Wearstler,
  Costes/Jacques Garcia, Geométrico/David Hicks, Mármore/Joseph Dirand) e uma
  extra (Jardim Digital/Antoni Tudisco). Cada cartão mostra uma mini-janela de
  prévia nas cores da paleta, as 11 amostras e as oito checagens de contraste
  (WCAG e distância OKLab entre o destaque e as cores de estado). "Usar
  Paleta" aplica o tema na hora, e a escolha é guardada.
- Cada paleta tem variação de Aumentar contraste. O que ela não declara
  (sintaxe, chips, GET/POST, terminal) vem da Praia da mesma aparência.

### Mudado

- Uma paleta clara ou escura define a aparência do app. Em Ajustes › Geral, a
  Aparência fica desabilitada e oferece "Voltar para a Praia". A Praia
  continua sendo o padrão e segue Sistema, Claro ou Escuro.
- Com uma paleta alternativa, a barra lateral usa a cor de barra lateral da
  paleta no lugar do material do sistema.

## [3.0.0] - 2026-10-08

Redesenho do front nativo com o design system "Mo baile · macOS 27 / Liquid
Glass" ([`docs/design/design-system/`](docs/design/design-system/)). A
versão MAIOR sobe porque a interface muda de estrutura: quem usa precisa
reaprender onde as coisas estão. O motor e o protocolo RPC não mudaram.
Decisões em [ADR 0002](docs/adr/0002-redesenho-liquid-glass.md).

### Mudado

- Janela em três colunas no padrão do macOS: barra lateral (Page Objects, Rede
  HTTP, Analytics e os passos do fluxo), espelho com workspace, e inspector
  recolhível (⌥⌘I) com hierarquia e atributos.
- As duas barras empilhadas viraram uma toolbar unificada (Liquid Glass no
  macOS 26): título e subtítulo da seção, pop-up de aparelho agrupado por iOS e
  Android (absorveu o seletor de plataforma), Repassar toque | Gravar passo,
  gravação, Rodar (a única cápsula tingida), busca e inspector. Com pouco
  espaço, o macOS manda os itens para o menu ».
- Estrutura do fluxo e Executar fluxo viraram sheets. Interromper é destrutivo
  e nunca é o botão padrão; Concluir fica desabilitado até o fim.
- O cartão de Correlação virou um popover, aberto pelo botão sob o espelho em
  Rede e Analytics.
- Rede e Analytics usam a tabela do sistema, que ordena pelo cabeçalho e
  redimensiona as colunas. O filtro foi para a busca da toolbar (⌘F).
- Cores do design system nas aparências Clara e Escura, com variantes de
  Aumentar contraste. O destaque é o flamingo escurecido `#C2456E`, também na
  seleção nativa (`AccentColor` compilado no empacotamento).
- Indicadores de status com ícone, cor e texto (antes, só um ponto colorido).
- Painéis abrem e fecham com mola; trocar de área é um crossfade de 180 ms.
- Botões com verbo e maiúscula em cada palavra principal ("Abrir Simulador",
  "Verificar de Novo", "Exportar HAR…").
- Largura mínima da janela: de 1320 pt para o mínimo das colunas abertas.

### Adicionado

- Janela de Ajustes (⌘,): aparência (Sistema, Claro, Escuro, guardada entre
  aberturas), seletor padrão e "Iniciar o espelho automaticamente"; a aba
  Conexões mostra os endereços do motor.
- Passos do fluxo na barra lateral. Escolher um passo destaca o código dele
  nos editores; menu de contexto com Copiar Locator e Copiar Seletor.
- Inspector: árvore expandida, com ← e → para recolher e expandir, menu de
  contexto (Copiar Locator, Copiar XPath, Copiar Atributos, Gravar como Passo)
  e o elemento escolhido destacado também no espelho.
- Menus Arquivo, Editar, Visualizar, Dispositivo, Automação e Janela com todas
  as ações da toolbar e atalhos (⌘1/⌘2/⌘3, ⌥1/⌥2, ⌃⌘Z Modo Zen, ⌘R, ⌘K,
  ⇧⌘E, ⌘S).
- Splash de abertura (1,5 s) com o mascote; reabre em Janela › Mostrar Splash.
- Rede: Copiar como cURL no menu de contexto e erro em linha quando o proxy
  não sobe, com "Tentar de Novo".
- Rede no iOS: "iPhone em Debug" lê pelo cabo as requisições do app em debug,
  sem proxy nem certificado (`netlog.start` / `netlog.stop`, a partir do log
  `CFNETWORK_DIAGNOSTICS=3`). Rede e Analytics mostram o mais novo no topo.

### Corrigido

- "Copiar tudo" dos atributos não fazia nada; agora copia.
- O atributo "enabled" mostrava `clickable`; passou a se chamar `clickable`.
- A execução de fluxo contava como aprovados todos os passos gravados e
  mostrava "tempo 0.0 s" fixo; agora conta os aprovados de fato e mede o tempo
  pelo log do runner.
- Sem tráfego capturado, "Gerar Asserção de Contrato" inseria um endpoint fixo
  com status 200; agora o botão fica desabilitado, e sem status a asserção não
  inventa um.
- O texto digitado nos passos de digitação aparece mascarado na barra lateral e
  na execução.
- O campo de busca da hierarquia não ganha mais foco sozinho ao abrir a janela.
- O editor recolore o código ao trocar de aparência.

### Removido

- `ScreenCatalogTests`, que fotografava as telas da 2.x; a janela 3.0 é
  fotografada por `WindowSnapshotTests` (com `MOBAILE_SNAPSHOT_DIR`).
- Componentes próprios substituídos por controles do sistema: `FluidPillButton`,
  `SegmentedControl`, `ActivityBadge`, `CanvasSwitch`, `UnderlineTabBar`,
  `CollapsedRail` e `PanelToggles`.

## [2.1.2] - 2026-10-06

### Adicionado

- `AGENTS.md` (importado pelo `CLAUDE.md`): todo agente que mexe em
  `engine/src/`, `apps/MoBaile/` ou `assets/` só conclui a tarefa com o
  "Mo baile (nativo).app" desta máquina reempacotado e verificado.
- `make verify-native` (`tools/verify_native_app.sh`): confere se a versão
  instalada é igual a `VERSION`, se o motor embutido é idêntico a
  `engine/src` e se o `engine.hello` responde pelo Python que o app usa.
  `make update-native` empacota e verifica.

## [2.1.1] - 2026-10-06

### Corrigido

- Execução de fluxo: o texto digitado não aparece mais no `flow.log`, nas
  notificações nem no stdout do motor; o log registra só o tamanho e o campo.
  Passo de digitação sem texto falha com motivo, em vez de digitar os textos
  inventados "Texto de Exemplo" ou "Texto de Teste".
- Proxy: redação de credenciais em corpo, URL, Location/Referer e erros;
  encaminhamento em blocos com teto de captura; recusas tipadas (400/413/501/502)
  sem chamar a origem; `Proxy-Authorization` não chega à origem.
- `flow.stop` cooperativo entre passos; falha de ADB reprova o passo.
- Front Swift preserva passos, edições e evidências quando o RPC falha e
  descarta respostas antigas de hierarquia pela geração.
- Gate de QA exige resumo válido, usa ferramentas falsas e portas efêmeras;
  testes Tkinter distinguem skip de erro.

### Acessibilidade

- Rótulos, estados e papéis para VoiceOver na toolbar, controles segmentados,
  abas, tabelas HTTP e de analytics, editores, espelho e estado vazio, com
  testes que leem a árvore de acessibilidade real do macOS.

### Documentação

- Revisão de QA de 05/10 (`docs/QA_2026-10-05.md`), relatório de pontos de
  melhoria (`docs/research/pontos-de-melhoria-2026-10-05.md`) e pendências da
  rodada de melhorias, com análise item a item e o trabalho parcial preservado
  (`docs/RODADA_2026-10-05_PENDENCIAS.md`).

## [2.1.0] - 2026-10-01

### Adicionado

- Tagueamento iOS no simulador: a aba Analytics lê o log do Firebase
  (`-FIRDebugEnabled`) pelo `log stream` do simulador, remontando a mensagem de
  várias linhas e mostrando um evento só por disparo, mesmo com o SDK logando
  cada evento em mais de um estágio.
- Tagueamento iOS em iPhone físico por cabo, via `pymobiledevice3` (dependência
  opcional `engine[ios-device]`). Seletor de origem na aba Analytics
  (Automático, Simulador ou o iPhone) e método `analytics.ios_devices`.
- Protocolo JSON-RPC v2 (etapa 1, "motor que não trava"): `engine.hello` com
  aperto de mão versionado, seis filas de despacho declaradas em
  `rpc/contract.py`, `$/cancelRequest` e `$/progress`.
- Cliente Swift com prazo por método vindo do motor, quadros sem acúmulo e
  reinício automático do motor quando ele cai.
- Estudo de mercado e plano de evolução em `docs/research/estudo-mercado/`.
- Versionamento: arquivo `VERSION`, este CHANGELOG, `tools/version.py`, hook de
  `pre-push` e verificação no CI.

### Corrigido

- Parar e reiniciar a escuta de analytics duplicava cada evento na interface.
- Estado da sessão protegido por lock e época; o desmonte do motor sobrevive a
  SIGTERM.

### Desempenho

- Import do motor de ~250 ms para ~60 ms, com dependências pesadas carregadas
  só quando usadas.

## [2.0.0] - 2026-09-08

Linha de base: primeira versão declarada, antes do versionamento formal. Motor
headless em Python com fronteira JSON-RPC, interface Tkinter e front nativo
SwiftUI em construção.
