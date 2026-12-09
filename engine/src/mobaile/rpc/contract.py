"""Tabela declarativa do contrato JSON-RPC.

Uma fonte de verdade so para tres consumidores que antes podiam divergir:

- o despacho do servidor, que usa `lane` para decidir em qual fila serial cada
  metodo roda;
- o front, que recebe a tabela inteira em `engine.hello` e usa `timeout_s` em
  vez de manter uma lista propria de tempos;
- os testes de deriva, que conferem esta tabela contra `EngineServer.methods`,
  contra as notificacoes emitidas no codigo e contra `docs/PROTOCOLO_RPC.md`.

Nada aqui faz I/O nem importa adapter: o modulo e barato de carregar e pode ser
lido por ferramenta externa sem subir o motor.
"""

from __future__ import annotations

from typing import Any

# Sobe quando uma mudanca obriga o front a mudar junto. A 1 era o contrato sem
# aperto de mao; a 2 trouxe `engine.hello`, filas, cancelamento e progresso.
PROTOCOL_VERSION = 2

# O que o motor sabe fazer alem de responder metodo. O front liga recurso
# opcional pelo que esta aqui, e nao pela versao do motor.
CAPABILITIES: tuple[str, ...] = ("cancel", "progress", "lanes")

# `inline` roda na thread que le o stdin e por isso so aceita metodo que
# responde em milissegundos. As demais sao filas seriais, cada uma com a sua
# thread: uma chamada lenta numa fila nao atrasa as outras. A divisao segue o
# pior caso de cada metodo, para consulta curta nunca esperar atras de longa:
#
# - fast: interacao e estado; nada ali passa de uns 2 s.
# - capture: leitura de tela e arvore, e a escuta passiva, que pre-aquece a
#   arvore e nao pode ter o `stop` ultrapassando o `start`.
# - services: servicos de fundo que o motor liga e desliga (proxy, tagueamento,
#   fluxo, gravacao de tela).
# - query: consultas ao ambiente, que levam segundos mas nunca minutos.
# - environment: preparo de ambiente, que leva minutos.
# - report: a aba Relatorio (ler spec e log, auditar, gerar arquivos, OCR dos
#   prints). Nao toca aparelho: nao pode atrasar o espelho nem ser atrasada
#   por um `wda.start`, e um OCR de minutos so segura outro pedido de relatorio.
# - project: a aba Execucao lendo o projeto do dono (registro, analise
#   estatica, doctor). O doctor leva ate um minuto (`pip check`); nao pode
#   segurar consulta de ambiente nem esperar um `wda.start`.
# - collect: coletas longas dos Logs do aparelho (arquivo de log do iPhone,
#   bugreport do Android, copia de falhas, carga de um .jsonl grande). Levam
#   minutos; na fila `services` obrigariam todo `stop` dela a esperar 15 min.
LANE_INLINE = "inline"
LANE_FAST = "fast"
LANE_CAPTURE = "capture"
LANE_SERVICES = "services"
LANE_QUERY = "query"
LANE_ENVIRONMENT = "environment"
LANE_REPORT = "report"
LANE_PROJECT = "project"
LANE_COLLECT = "collect"
WORKER_LANES: tuple[str, ...] = (
    LANE_FAST, LANE_CAPTURE, LANE_SERVICES, LANE_QUERY, LANE_ENVIRONMENT, LANE_REPORT, LANE_PROJECT, LANE_COLLECT,
)
LANES: tuple[str, ...] = (LANE_INLINE, *WORKER_LANES)

DEFAULT_TIMEOUT_S = 15

# Notificacoes que o cliente manda para o motor. Nao entram em `METHODS` porque
# nao tem resposta, nem fila, nem prazo: sao tratadas na propria leitura.
CANCEL_REQUEST = "$/cancelRequest"
CLIENT_NOTIFICATIONS: tuple[str, ...] = (CANCEL_REQUEST,)

PROGRESS = "$/progress"


def _spec(lane: str = LANE_FAST, timeout_s: float = DEFAULT_TIMEOUT_S, progress: bool = False) -> dict[str, Any]:
    return {"lane": lane, "timeout_s": timeout_s, "progress": progress}


# `timeout_s` e quanto o front espera antes de mandar `$/cancelRequest` e
# desistir, contando o tempo de fila. Os valores grandes nao sao folga: compilar
# o WDA na primeira vez leva minutos, e um AVD frio leva mais de um minuto.
#
# Pedido que estoura o prazo ainda na fila sai dela sem efeito, o que e o certo
# para uma consulta. Para um `stop` nao e: perder o pedido deixa a escuta, o
# proxy ou a gravacao ligados. Por isso cada `stop` espera o proprio tempo mais o
# pior caso de quem pode estar na frente dele na fila.
METHODS: dict[str, dict[str, Any]] = {
    # Sessao e diagnostico
    "engine.hello": _spec(LANE_INLINE, 5),
    "engine.info": _spec(),
    "engine.shutdown": _spec(LANE_INLINE, 5),
    "session.select_device": _spec(),
    # Le listas em memoria: fila rapida.
    "session.correlate": _spec(),
    "devices.list": _spec(LANE_QUERY),
    "devices.watch_start": _spec(),
    "devices.watch_stop": _spec(),
    # Ambiente e inicializacao
    "diagnostics.check": _spec(LANE_QUERY, 30, progress=True),
    # O que esta instalado (tela Inicio). So procura arquivo: e rapido.
    "setup.check": _spec(LANE_QUERY, 10),
    # Le o mesmo diagnostico do setup.check e lista simuladores e emuladores.
    "home.summary": _spec(LANE_QUERY, 20),
    "home.forget_recent": _spec(),
    "simulators.list": _spec(LANE_QUERY),
    "simulators.boot": _spec(LANE_ENVIRONMENT, 180, progress=True),
    "simulators.shutdown": _spec(LANE_ENVIRONMENT),
    "emulators.list": _spec(LANE_QUERY),
    "emulators.boot": _spec(LANE_ENVIRONMENT, 120, progress=True),
    "wda.start": _spec(LANE_ENVIRONMENT, 600, progress=True),
    "wda.status": _spec(LANE_QUERY),
    # iPhone fisico (ADR 0010): encerra runner e repasses. Fila rapida para
    # tambem interromper um `wda.start` em andamento na fila de ambiente.
    "wda.stop": _spec(),
    # Gravacao de tela. Fica em `services`, e nao em `environment`: um
    # `recording.stop` atras de um `wda.start` de minutos estouraria o prazo e
    # deixaria o `screenrecord` gravando.
    "recording.start": _spec(LANE_SERVICES),
    "recording.stop": _spec(LANE_SERVICES, 60),
    "recording.status": _spec(),
    # Tela e hierarquia. `hierarchy.dump` so emite progresso quando cai no
    # caminho do Appium, que e o que pode levar dezenas de segundos.
    "screen.capture": _spec(LANE_CAPTURE, 20),
    "screen.size": _spec(LANE_CAPTURE, 20),
    "hierarchy.dump": _spec(LANE_CAPTURE, 60, progress=True),
    "hierarchy.element_at": _spec(),
    # Interacao
    "input.tap": _spec(),
    "input.text": _spec(),
    # Espelho
    # `format` (jpeg|png) e `quality` desde 3.6; o quadro sai com `format` e
    # `image_base64` (e `png_base64` quando PNG).
    "stream.start": _spec(),
    "stream.stop": _spec(),
    "stream.stats": _spec(),
    # Janela oculta (PERF-1): para de capturar sem desligar; nao vale durante
    # flow nem escuta passiva (`kept_for`).
    "stream.pause": _spec(),
    "stream.resume": _spec(),
    # Perfis de desempenho (PERF-3). `signals` com prazo curto: sem resposta,
    # o front aplica sozinho a parte visual do modo leve (freio local).
    "perf.signals": _spec(timeout_s=5),
    "perf.set_preference": _spec(),
    "perf.status": _spec(),
    "scrcpy.start": _spec(),
    "scrcpy.stop": _spec(),
    "scrcpy.status": _spec(),
    # Rede e tagueamento
    "proxy.start": _spec(LANE_SERVICES, 30),
    "proxy.stop": _spec(LANE_SERVICES, 60),
    "proxy.events": _spec(LANE_SERVICES),
    "proxy.clear": _spec(LANE_SERVICES),
    # Le o estado do proxy no aparelho (adb) e o historico: fila de servicos.
    "proxy.diagnose": _spec(LANE_SERVICES, 20),
    # Lista os iPhones (ate 15 s) e espera o log comecar (ate 20 s).
    "netlog.start": _spec(LANE_SERVICES, 45),
    "netlog.stop": _spec(LANE_SERVICES, 60),
    # Rede do iPhone por cabo (pcapd): lista iPhones (ate 15 s) e espera o
    # servico abrir (ate 20 s); o `stop` escala interromper/terminar/matar
    # (ate uns 8 s). `summary` le o resumo ja montado na thread de leitura.
    "ios_pcap.start": _spec(LANE_SERVICES, 45),
    "ios_pcap.stop": _spec(LANE_SERVICES, 60),
    "ios_pcap.summary": _spec(LANE_SERVICES),
    "airplay.start": _spec(LANE_SERVICES, 30),
    "airplay.stop": _spec(LANE_SERVICES, 60),
    "airplay.status": _spec(LANE_QUERY),
    "ios_screen.snapshot": _spec(LANE_SERVICES, 45),
    "analytics.start": _spec(LANE_SERVICES, 20),
    "analytics.stop": _spec(LANE_SERVICES, 60),
    "analytics.events": _spec(LANE_SERVICES),
    "analytics.clear": _spec(LANE_SERVICES),
    # Lista iPhones por cabo; abre lockdown em cada um, entao e consulta.
    "analytics.ios_devices": _spec(LANE_QUERY),
    # Geracao de codigo e execucao
    "codegen.record": _spec(),
    "codegen.steps": _spec(),
    "codegen.reset": _spec(),
    "codegen.save": _spec(),
    # Arvore Projeto da aba Page Objects: arquivo pequeno (ate 1 MB) em disco
    # local, como o `codegen.save`.
    "workspace.tree": _spec(),
    "workspace.read": _spec(),
    "workspace.write": _spec(),
    "flow.run": _spec(LANE_SERVICES, 30),
    "flow.stop": _spec(LANE_SERVICES, 60),
    "flow.status": _spec(LANE_SERVICES),
    # Flow declarativo no formato do Maestro. Validar e exportar nao tocam
    # aparelho; rodar divide a trava e as notificacoes com `flow.run`.
    "flow.maestro_check": _spec(),
    "flow.maestro_export": _spec(),
    "flow.maestro_run": _spec(LANE_SERVICES, 30),
    # Escuta passiva. `start` e `stop` na mesma fila, para o `stop` nunca passar
    # na frente de um `start` ainda em andamento. `status` so le uma referencia
    # e fica na rapida: nao ha ordem a preservar, e esperar um dump de 60 s para
    # responder "ligada ou nao" nao faz sentido.
    "passive.start": _spec(LANE_CAPTURE, 60),
    "passive.stop": _spec(LANE_CAPTURE, 75),
    "passive.status": _spec(),
    # Relatorio de tagueamento. `audit` e `export` levam segundos (o board
    # embute os prints); `import` compila o leitor de OCR na primeira vez, o que
    # sozinho passa de um minuto.
    "report.spec": _spec(LANE_REPORT),
    "report.audit": _spec(LANE_REPORT, 60, progress=True),
    "report.export": _spec(LANE_REPORT, 120, progress=True),
    "report.import": _spec(LANE_REPORT, 600, progress=True),
    # Checklist da importação em HTML: lê um .md pequeno e grava um arquivo.
    "report.checklist_export": _spec(LANE_REPORT, 30),
    # Edição de um card: lê ou grava um arquivo pequeno, sem progresso.
    "report.card": _spec(LANE_REPORT),
    "report.card_update": _spec(LANE_REPORT),
    # Editor de spec: todos os cards de uma vez, na leitura e na gravação.
    "report.cards": _spec(LANE_REPORT),
    "report.cards_update": _spec(LANE_REPORT),
    # Aba Execucao (B1): o projeto de automacao do dono. Registro e analise
    # estatica so leem arquivos pequenos do projeto, sem executar nada.
    "project.open": _spec(LANE_PROJECT),
    "project.list": _spec(LANE_PROJECT),
    "project.forget": _spec(LANE_PROJECT),
    "project.inspect": _spec(LANE_PROJECT, 30),
    # Override de interpretador e entrada; devolve o inspect (que, sem
    # interpretador, sonda os Pythons da maquina em ate uns 4 s).
    "project.configure": _spec(LANE_PROJECT, 30),
    # "Confiar neste projeto?" respondido: reanalisa e grava a impressao.
    "project.trust": _spec(LANE_PROJECT),
    # Doctor: o Python do projeto (`importlib.metadata`, `pip check` de ate
    # 60 s), Appium e aparelho, so leitura. Progresso por checagem.
    "project.doctor": _spec(LANE_PROJECT, 180, progress=True),
    # Execucao do main do dono. Fica em `services`, com `flow.*`: dividir a
    # fila e o que impede um flow e uma execucao de comecarem juntos. O
    # `start` fecha a sessao do Appium (ate 10 s) e sobe o video; o `stop`
    # escala SIGINT, SIGTERM e SIGKILL em ate uns 8 s.
    "run.start": _spec(LANE_SERVICES, 30),
    "run.stop": _spec(LANE_SERVICES, 60),
    "run.status": _spec(),
    # Logs do aparelho (3.34.0). O `start` espera o filho do iPhone conectar
    # (ate 20 s) e, se ele falhar, o go-ios (ate 8 s). Filtro, estado e
    # limpeza so mexem no anel em memoria.
    "devlog.start": _spec(LANE_SERVICES, 45),
    "devlog.stop": _spec(LANE_SERVICES, 60),
    "devlog.filter": _spec(),
    "devlog.status": _spec(),
    "devlog.clear": _spec(),
    "devlog.save": _spec(LANE_QUERY, 30),
    "devlog.load": _spec(LANE_COLLECT, 300),
    # Lista abre o servico de falhas e faz um `stat` por arquivo.
    "crash.list": _spec(LANE_SERVICES, 40),
    "crash.read": _spec(LANE_QUERY, 45),
    "crash.pull": _spec(LANE_COLLECT, 300),
    # Coleta do arquivo de log (ate 10 min) mais a conversao (ate uns 5 min).
    "logarchive.collect": _spec(LANE_COLLECT, 900, progress=True),
    "bugreport.collect": _spec(LANE_COLLECT, 900, progress=True),
}

# Tudo que o motor empurra sem `id`. O teste de deriva confere esta lista contra
# cada chamada a `notify` do codigo, para o front nunca receber metodo que nao
# conhece.
NOTIFICATIONS: tuple[str, ...] = (
    "stream.frame",
    "stream.settled",
    "stream.error",
    "scrcpy.exited",
    "airplay.connected",
    "airplay.streaming",
    "airplay.disconnected",
    "airplay.exited",
    "proxy.event",
    "analytics.event",
    "device.changed",
    "home.changed",
    "passive.step",
    "passive.skipped",
    "passive.text",
    "flow.log",
    "flow.step",
    "flow.finished",
    "run.log",
    "run.finished",
    "perf.profile",
    "devlog.entries",
    "devlog.stopped",
    PROGRESS,
)


def lane_of(method: str) -> str:
    """Fila de um metodo. O que nao esta na tabela vai para a rapida."""
    return METHODS.get(method, {}).get("lane", LANE_FAST)


def hello_payload(engine_version: str, log_path: str | None = None) -> dict[str, Any]:
    """Resultado de `engine.hello`. Copia a tabela para ninguem altera-la por fora.

    `log_path` e o arquivo de log deste motor, ou `None` quando ele subiu so
    com stderr. Campo aditivo: o protocolo continua na mesma versao.
    """
    return {
        "protocol_version": PROTOCOL_VERSION,
        "engine_version": engine_version,
        "capabilities": list(CAPABILITIES),
        "methods": {name: dict(spec) for name, spec in METHODS.items()},
        "notifications": list(NOTIFICATIONS),
        "log_path": log_path,
    }
