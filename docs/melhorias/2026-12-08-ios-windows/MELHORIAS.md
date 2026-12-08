# iPhone físico no Windows (3.30.0)

Pedido do dono em 8/12/2026: aplicar o plano grátis de iOS no Windows e fazer
o pacote do release trazer o máximo de pré-condições já dentro. A decisão está
no [ADR 0010](../../adr/0010-ios-no-windows.md).

## O que entrou

| Frente | Arquivos principais | Prova sem iPhone |
|---|---|---|
| Ambiente e Início | `services/setup.py`, `services/home.py`, `adapters/ios_device_log.py` | `test_setup.py`, `test_home.py`, `test_ios_device_log.py` |
| Rede por `pcapd` | `adapters/ios_pcap.py`, `adapters/pcapng_reader.py`, `ios_pcap.*` no `server.py` | 35 testes com pcapng sintético, inclusive arquivo cortado no meio |
| WDA sem Mac | `adapters/ios_wda_launcher.py`, `ios_wda.py`, `flow_devices.py`, `devices.py`, `wda.*` no `server.py` | 35 testes com processos falsos |
| Pacote | `requirements-embed.txt`, `ios-tools.json`, `package_windows_app.ps1`, `verify_windows_app.py`, `windows.yml`, `THIRD_PARTY_NOTICES.md` | pacote x64 gerado e conferido nesta máquina |
| App do Windows | `HomeViewModel`, `EnvironmentViewModel`, `EnvironmentPage`, `EngineLocator` | 48 testes .NET e build Release x64 |

## O que ainda não foi provado

Nenhum iPhone foi ligado a este PC durante o trabalho. Falta conferir com o
aparelho:

- o serviço da Apple respondendo na porta 27015 depois do winget;
- o `pcapd` mandando pacotes pelo serviço da Apple no Windows, e o nome do
  processo (`EProcName`) do tráfego que passa pelo `nsurlsessiond`;
- o WDA assinado com Apple ID grátis subindo por `developer dvt xcuitest`, com
  o túnel userspace do iOS 17.4+;
- os textos reais de erro de assinatura vencida, que hoje são reconhecidos por
  trecho de texto;
- a escala de pontos do `/screenshot` e do `/window/size` num aparelho real.

## Ficou para depois

- Espelho em vídeo pelo DisplayService (iOS 27+, HEVC) e AirPlay pelo UxPlay.
- Captura de toques da escuta passiva (`passive.start`) no iPhone físico.
- Gerar a fixture completa no Mac. No Windows subiram só as linhas de versão.
