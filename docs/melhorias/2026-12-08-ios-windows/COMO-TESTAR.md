# Como testar o iPhone no Windows

Precisa de um iPhone, um cabo e o zip `MoBaile-3.30.0-windows-x64.zip`.

1. **Serviço da Apple.** Abra o Mo baile, vá em **Ambiente** e, no item
   *Suporte a iPhone da Apple*, copie e rode o comando de instalação (ou rode
   `tools\setup\instalar-windows.ps1 ios` no código-fonte). O Windows pede
   permissão de administrador uma vez. O item deve ficar verde.
2. **Confiar.** Conecte o iPhone, desbloqueie e toque em **Confiar**. Ele deve
   aparecer na tela **Início** como alvo iOS.
3. **Analytics.** Abra um app com o tagueamento e ligue a escuta: os eventos
   `I-ACS` chegam ao vivo.
4. **Rede.** Ligue a captura do iPhone (`ios_pcap.start`) e use o app: as
   conexões entram na aba Rede com a marca pcap, com host, SNI e bytes.
5. **Espelho e toque.**
   - Ligue o **Modo de desenvolvedor** em Ajustes › Privacidade e Segurança
     (o iPhone reinicia).
   - Assine `tools\ios\WebDriverAgentRunner-Runner.zip` com o seu Apple ID
     grátis (Impactor, de código aberto, ou Sideloadly) e instale.
   - No Mo baile, inicie o WDA. O espelho deve abrir, e o toque e a árvore
     devem responder.
   - Confira em `wda.status` os dias que faltam para a assinatura vencer.
6. Anote a versão do iOS e o que falhou: os textos de erro do aparelho real
   ajudam a ajustar o lançador.
