# ADR 0010 — iPhone físico no Windows, sem Mac e sem custo

Data: 2026-12-08
Status: aceito

Substitui o item 6 do [ADR 0009](0009-app-windows-winui.md) ("O iOS fica de
fora porque depende do Xcode").

## Contexto

No Mac, todo o iOS passa pelo Xcode (simulador, `simctl`) e pelo
WebDriverAgent (WDA) que o Appium compila. No Windows não existe Xcode, e o
ADR 0009 escondeu o iOS.

A pesquisa de 8/12/2026 comparou o iPhoneMirror (GPL-3.0 mais uma ponte de
toque só para uso não comercial, driver de kernel e nenhuma árvore de
elementos), Mac remoto, fazendas na nuvem e as ferramentas abertas. O dono
fixou duas condições: o Mo baile não é vendido (estudo e apoio ao trabalho) e
**tudo precisa ser de graça**.

## Decisão

1. **iPhone físico por cabo, sem Mac.** O simulador continua só no Mac.
2. **pymobiledevice3 é o caminho principal.** Ele é GPL-3.0, então roda só como
   processo filho, como já roda no Mac (ADR 0004). Só os pontos de entrada dos
   filhos (`python -m mobaile.adapters.ios_device_log` e `ios_pcap`) o
   importam, ou o motor chama a linha de comando dele. O processo do motor
   nunca o carrega, e o Mo baile segue MIT.
   - Analytics ao vivo e logs CFNetwork: `os_trace_relay`, sem túnel, sem
     administrador, sem Modo de desenvolvedor.
   - Rede: captura `pcapd` por app (hosts, DNS, SNI, bytes, tempos), sem
     certificado e imune a pinning. Não mostra o corpo HTTPS.
   - WDA: Modo de desenvolvedor, DDI montada, `developer dvt xcuitest` com o
     WDA já instalado e as portas 8100 e 9100 encaminhadas. A partir daí o
     `IOSBridge` fala com o WDA como no Mac.
3. **go-ios (MIT) é a reserva** para lançar o WDA quando o pymobiledevice3
   falhar. Ele vai no pacote, mas no iOS 17+ o túnel dele pede o `wintun.dll`
   e administrador, que o Mo baile não instala.
4. **A assinatura do WDA é da pessoa.** O pacote leva o WDA do Appium **sem
   assinatura**. A pessoa assina com o próprio Apple ID grátis (Sideloadly), e a
   assinatura vence em 7 dias. O motor guarda quando viu o WDA funcionar e avisa
   antes de vencer. Conta paga, Mac emprestado e nuvem ficam fora por custo.
5. **O pacote leva o máximo de pré-condições:** pymobiledevice3 no Python
   embutido, `ios.exe` do go-ios e o WDA sem assinatura, cada um conferido por
   SHA-256. O Apple Mobile Device Support não pode ser redistribuído: a tela
   Ambiente o instala pelo winget (`Apple.AppleMobileDeviceSupport`), com uma
   permissão de administrador. No iPhone ficam três ações que só o dono do
   aparelho faz: Confiar, Modo de desenvolvedor e a assinatura do WDA.

## Consequências

- O iOS volta ao Windows sem custo: Analytics, rede por pcap, toque, árvore,
  Page Objects e espelho MJPEG, este último quando o WDA roda.
- O zip x64 do Windows chega a 219,6 MB com o pymobiledevice3 e as
  dependências dele (o maior peso é o ffmpeg do PyAV). No arm64 faltam
  `lzfse` e `pylzss`: lá ficam Analytics e Rede, mas não o WDA.
- Com Apple ID grátis, o WDA precisa ser reassinado toda semana. A assinatura
  grátis ainda não foi provada com um iPhone real: sem ela, ficam Analytics,
  rede e o espelho.
- Atualizações do iOS podem quebrar o pymobiledevice3 ou o go-ios até eles
  acompanharem. As versões ficam fixas no pacote e sobem de propósito.
- Ficaram para depois: espelho em vídeo pelo DisplayService (iOS 27+, HEVC
  pelo PyAV) e AirPlay pelo UxPlay. Os dois dependem de testar com aparelho.
