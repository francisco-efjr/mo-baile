"""Receptor AirPlay: a tela do iPhone sem cabo (3.33.0; sem PIN desde 3.33.1).

O Mo baile vira um destino do Espelhar Tela do iPhone. Quem recebe é o UxPlay
(GPL-3.0), que roda como programa à parte, como o pymobiledevice3 e o
scrcpy: o motor só o lança, lê a saída e encerra a árvore.

O que a Apple documenta e o motor segue (guia de implantação do AirPlay):

- a descoberta é por Bonjour (`_airplay._tcp` e `_raop._tcp`) na mesma
  sub-rede; no Windows, o Bonjour (dnssd.dll) precisa estar instalado;
- sem código na tela por padrão (3.33.1): o UxPlay 1.73.7 recusa a prova
  de PIN do iOS 27 ("client_proof_len 20 invalid") e o iPhone pede o código
  sem fim. Quem entra é quem está na mesma rede Wi-Fi (com senha). O PIN
  continua disponível com `pin=True` para quando o UxPlay corrigir;
- portas fixas (`-p`: TCP 7000, 7001 e 7100; UDP 6000, 6001 e 7011), para o
  Firewall do Windows perguntar uma vez só.

O UxPlay não é um receptor aprovado pela Apple (não tem o chip MFi): funciona
por engenharia reversa, e uma versão nova do iOS pode quebrá-lo.

Toda a saída do UxPlay vai para `airplay.log`, na pasta de logs do motor,
recriado a cada início: é o que mostra por que um iPhone não conectou.

A janela de vídeo é do próprio UxPlay e só aparece quando o iPhone começa a
espelhar; o app do Windows a pendura na Tela do aparelho, como faz com o
scrcpy.
"""

from __future__ import annotations

import logging
import os
import re
import secrets
import subprocess
import sys
import threading
from collections import deque
from collections.abc import Callable
from pathlib import Path

from mobaile import compat

logger = logging.getLogger(__name__)

DEFAULT_NAME = "Mo baile"
TAIL_LINES = 40
# Portas do `-p` do UxPlay (fixas): o que o Firewall precisa liberar.
PORTS = {"tcp": [7000, 7001, 7100], "udp": [6000, 6001, 7011]}
# No Windows a janela de vídeo sai do d3d11videosink, com título fixo.
VIDEO_SINK: tuple[str, ...] = ("-vs", "d3d11videosink") if sys.platform == "win32" else ()
VIDEO_WINDOW_TITLE = "Direct3D11 renderer"
_NAME_OK = re.compile(r"^[\w .\-]{1,40}$", re.UNICODE)

# Linhas que o UxPlay escreve e o que cada uma quer dizer. Conferidas no
# código da versão empacotada (tools/windows/airplay-tools.json).
EVENTS: tuple[tuple[str, re.Pattern[str]], ...] = (
    ("client", re.compile(r"connection request from (?P<client>.+?)(?: \(|$)", re.IGNORECASE)),
    ("connected", re.compile(r"Accepted IPv[46] client on socket", re.IGNORECASE)),
    ("video", re.compile(r"Begin streaming to GStreamer video pipeline", re.IGNORECASE)),
    ("disconnected", re.compile(r"Connection closed (?:on|for) socket", re.IGNORECASE)),
)

_EXIT_HINTS = (
    ("dnssd", "O Bonjour não está instalado. Instale o Bonjour (serviço da Apple) e tente de novo."),
    ("dns_sd", "O Bonjour não está instalado. Instale o Bonjour (serviço da Apple) e tente de novo."),
    ("address already in use", "Outra cópia de um receptor AirPlay já está usando as portas 7000/7100. Feche-a e tente de novo."),
    ("bind", "As portas do AirPlay (7000/7100) estão ocupadas por outro programa."),
)


def new_pin() -> str:
    """PIN de 4 dígitos, sem começar por zero (o UxPlay pede exatamente 4)."""
    return str(1000 + secrets.randbelow(9000))


def bundled_dir() -> Path | None:
    """Pasta do UxPlay do pacote do Windows (tools/airplay/uxplay)."""
    raizes = []
    env = os.environ.get("MOBAILE_AIRPLAY_TOOLS_DIR")
    if env:
        raizes.append(Path(env))
    raizes.append(Path(__file__).resolve().parents[4] / "tools" / "airplay")
    for raiz in raizes:
        for pasta in (raiz / "uxplay", raiz):
            if (pasta / compat.executable_name("uxplay")).is_file():
                return pasta
    return None


def locate_uxplay() -> str | None:
    pasta = bundled_dir()
    if pasta is not None:
        return str(pasta / compat.executable_name("uxplay"))
    return compat.find_tool("uxplay")


def dns_sd_available() -> bool:
    """O AirPlay se anuncia por Bonjour. No Windows ele vem do serviço da Apple."""
    if sys.platform != "win32":
        return True
    sistema = Path(os.environ.get("SYSTEMROOT", r"C:\Windows")) / "System32" / "dnssd.dll"
    return sistema.is_file()


def build_command(uxplay: str, name: str, pin: str | None) -> list[str]:
    codigo = ["-pin", pin] if pin else []
    return [uxplay, "-n", name, "-nh", *codigo, "-p", *VIDEO_SINK]


def log_path() -> Path | None:
    """`airplay.log` ao lado do engine.log; None se a pasta não servir."""
    try:
        from mobaile.security.paths import logs_dir

        return logs_dir() / "airplay.log"
    except OSError:
        return None


def child_env(uxplay: str) -> dict[str, str]:
    """GStreamer só com os plugins do pacote, e o registro numa pasta gravável."""
    env = os.environ.copy()
    pasta = Path(uxplay).parent
    plugins = pasta / "lib" / "gstreamer-1.0"
    if plugins.is_dir():
        env["GST_PLUGIN_PATH"] = str(plugins)
        env["GST_PLUGIN_SYSTEM_PATH"] = str(plugins)
        scanner = pasta / compat.executable_name("gst-plugin-scanner")
        if scanner.is_file():
            env["GST_PLUGIN_SCANNER"] = str(scanner)
        registro = compat.user_logs_dir().parent / "gstreamer"
        try:
            registro.mkdir(parents=True, exist_ok=True)
            env["GST_REGISTRY"] = str(registro / "registry.bin")
        except OSError:
            pass
    return env


def exit_message(tail: list[str], code: int | None) -> str:
    texto = "\n".join(tail).lower()
    for chave, frase in _EXIT_HINTS:
        if chave in texto:
            return frase
    erros = [linha for linha in tail if "error" in linha.lower() or "erro" in linha.lower()]
    detalhe = erros[-1] if erros else (tail[-1] if tail else "")
    base = "O receptor AirPlay fechou"
    if code is not None:
        base += f" (código {code})"
    return f"{base}. {detalhe}".strip()


class AirPlayReceiver:
    """Mantém o UxPlay e avisa conexões, início do vídeo e quedas."""

    def __init__(self, notify: Callable[[str, dict], None] | None = None,
                 uxplay_path: str | None = None) -> None:
        self._notify = notify
        self.uxplay_path = uxplay_path or locate_uxplay()
        self._lock = threading.Lock()
        self._proc: subprocess.Popen | None = None
        self.name = DEFAULT_NAME
        self.pin: str | None = None
        self.connected = False
        self.streaming = False
        self.client: str | None = None
        self._tail: deque[str] = deque(maxlen=TAIL_LINES)
        self._abertas = 0  # conexões TCP abertas pelo iPhone

    # ------------------------------------------------------------ estado

    def is_available(self) -> bool:
        return bool(self.uxplay_path) and os.path.isfile(self.uxplay_path)

    def is_running(self) -> bool:
        with self._lock:
            return self._proc is not None and self._proc.poll() is None

    @property
    def pid(self) -> int | None:
        with self._lock:
            proc = self._proc
        return proc.pid if proc is not None and proc.poll() is None else None

    def status(self) -> dict:
        return {
            "available": self.is_available(),
            "bonjour": dns_sd_available(),
            "running": self.is_running(),
            "connected": self.connected,
            "streaming": self.streaming,
            "client": self.client,
            "name": self.name,
            "pin": self.pin if self.is_running() else None,
            "pid": self.pid,
            "ports": PORTS,
            "window_title": VIDEO_WINDOW_TITLE,
        }

    # ------------------------------------------------------------ ciclo

    def start(self, name: str = DEFAULT_NAME, pin: bool = False) -> dict:
        from mobaile.domain.errors import EngineError, InvalidInputError

        nome = (name or DEFAULT_NAME).strip()
        if not _NAME_OK.match(nome):
            raise InvalidInputError("Nome do receptor inválido: use até 40 letras, números, espaço, ponto ou hífen.")
        if not self.is_available():
            raise EngineError("O receptor AirPlay (UxPlay) não está instalado nesta cópia do Mo baile.")
        if not dns_sd_available():
            raise EngineError("O Bonjour não está instalado. Sem ele o iPhone não acha o Mo baile no Espelhar Tela. "
                              "Instale o Bonjour (serviço da Apple) e tente de novo.")
        if self.is_running() and nome == self.name and bool(self.pin) == pin:
            return self.status()
        self.stop()
        codigo = new_pin() if pin else None
        assert self.uxplay_path is not None
        try:
            proc = subprocess.Popen(
                build_command(self.uxplay_path, nome, codigo),
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                stdin=subprocess.DEVNULL,  # o stdin do motor é o canal JSON-RPC
                env=child_env(self.uxplay_path),
                **compat.new_process_group_kwargs(),
            )
            compat.track_process_group(proc)
        except OSError as exc:
            raise EngineError(f"Não consegui iniciar o receptor AirPlay: {exc}") from exc
        tail: deque[str] = deque(maxlen=TAIL_LINES)
        with self._lock:
            self._proc, self._tail = proc, tail
            self.name, self.pin = nome, codigo
            self._abertas = 0
            self.connected = self.streaming = False
            self.client = None
        threading.Thread(target=self._watch, args=(proc, tail, log_path()), daemon=True,
                         name="mobaile-airplay-vigia").start()
        return self.status()

    def stop(self) -> None:
        with self._lock:
            proc, self._proc = self._proc, None
            self.connected = self.streaming = False
            self.client = None
        if proc is not None:
            _stop_tree(proc)

    # ------------------------------------------------------------ saída

    def notify(self, metodo: str, dados: dict) -> None:
        if self._notify is None:
            return
        try:
            self._notify(metodo, dados)
        except Exception:
            logger.exception("Falha ao avisar %s.", metodo)

    def handle_line(self, linha: str) -> None:
        """Traduz uma linha do UxPlay em estado e notificação."""
        for evento, padrao in EVENTS:
            achado = padrao.search(linha)
            if not achado:
                continue
            if evento == "client":
                self.client = achado.group("client").strip()
            elif evento == "connected":
                self._abertas += 1
                if not self.connected:
                    self.connected = True
                    self.notify("airplay.connected", {"client": self.client})
            elif evento == "video" and not self.streaming:
                self.connected = self.streaming = True
                self.notify("airplay.streaming", {"client": self.client, "pid": self.pid})
            elif evento == "disconnected":
                # O iPhone abre e fecha várias conexões (o pareamento fecha a
                # dele e abre outra): só cai de vez quando não sobra nenhuma.
                self._abertas = max(0, self._abertas - 1)
                if self._abertas == 0 and self.connected:
                    self.connected = self.streaming = False
                    self.notify("airplay.disconnected", {"client": self.client})
            return

    def _watch(self, proc: subprocess.Popen, tail: deque[str], destino: Path | None = None) -> None:
        arquivo = None
        if destino is not None:
            try:
                arquivo = open(destino, "w", encoding="utf-8", errors="replace")  # noqa: SIM115
            except OSError:
                arquivo = None
        if proc.stdout is not None:
            try:
                for bruto in iter(proc.stdout.readline, b""):
                    if not isinstance(bruto, bytes):
                        break
                    linha = bruto.decode("utf-8", errors="replace").strip()
                    if not linha:
                        continue
                    tail.append(linha)
                    if arquivo is not None:
                        try:
                            arquivo.write(linha + "\n")
                            arquivo.flush()
                        except OSError:
                            arquivo = None
                    with self._lock:
                        meu = self._proc is proc
                    if meu:
                        self.handle_line(linha)
            except (OSError, ValueError):
                pass
        if arquivo is not None:
            try:
                arquivo.close()
            except OSError:
                pass
        code = proc.wait()
        with self._lock:
            meu = self._proc is proc
            if meu:
                self._proc = None
                self.connected = self.streaming = False
        if not meu:
            return  # stop() pediu
        mensagem = exit_message(list(tail), code)
        logger.warning("Receptor AirPlay fechou sozinho: %s", mensagem)
        self.notify("airplay.exited", {"message": mensagem})


def _stop_tree(proc: subprocess.Popen) -> None:
    for step, prazo in (("terminate", 2.0), ("kill", 2.0)):
        try:
            if not compat.group_alive(proc):
                return
            compat.signal_process_group(proc, step)
        except ProcessLookupError:
            return
        except (OSError, ValueError) as exc:
            logger.debug("Degrau %s da parada do AirPlay falhou: %s", step, exc)
        try:
            proc.wait(timeout=prazo)
        except subprocess.TimeoutExpired:
            continue
        except Exception:
            return
