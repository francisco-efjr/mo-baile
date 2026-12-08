import atexit
import logging
import os
import subprocess
import threading
import time
import uuid
from collections import deque
from collections.abc import Callable
from pathlib import Path

from mobaile import compat
from mobaile.domain.errors import EngineError
from mobaile.security import validate_device_id

logger = logging.getLogger(__name__)

# O vídeo tem este tempo para fechar o MP4 depois do SIGINT.
RECORD_CLOSE_S = 15.0
# A gravação só começa quando o servidor do scrcpy conecta no aparelho. Ele
# anuncia isso com `[server] INFO: Device: …`, que chega pelo stdout na hora
# (vem do processo do servidor, não do buffer do scrcpy; o "Recording started"
# do próprio scrcpy só aparece no fim, porque o stdout dele vai bufferizado
# para o pipe). No emulador a linha sai em ~0,3-0,6 s; por USB pode passar.
RECORD_READY_TIMEOUT_S = 5.0
RECORD_READY_MARGIN_S = 0.2
RECORD_READY_MARKER = "[server] INFO: Device:"


# Titulo da janela embutida (3.32.0). O app do Windows acha a janela por ele e
# pelo pid, entao precisa ser unico por execucao.
EMBED_TITLE_PREFIX = "MoBaile-scrcpy-"
# Fora da tela ate o app pegar a janela: sem isso ela pisca solta no desktop.
OFFSCREEN = -32000
# Linhas finais da saida do scrcpy, para explicar quando ele cai sozinho.
TAIL_LINES = 30

_EXIT_HINTS = (
    ("unauthorized", "O aparelho nao autorizou a depuracao USB. Aceite o aviso no Android e tente de novo."),
    ("device offline", "O aparelho esta offline para o adb. Reconecte o cabo ou reinicie a depuracao."),
    ("not found", "O aparelho nao esta mais conectado."),
    ("could not find any adb device", "O aparelho nao esta mais conectado."),
)


def bundled_dir() -> Path | None:
    """Pasta do scrcpy que vai no pacote do Windows (tools/android/scrcpy).

    `MOBAILE_ANDROID_TOOLS_DIR` (posto pelo app) aponta para tools/android. Sem
    ela, vale o lugar fixo do pacote: <app>/tools/android, irmao de engine/.
    """
    raizes = []
    env = os.environ.get("MOBAILE_ANDROID_TOOLS_DIR")
    if env:
        raizes.append(Path(env))
    raizes.append(Path(__file__).resolve().parents[4] / "tools" / "android")
    for raiz in raizes:
        for pasta in (raiz / "scrcpy", raiz):
            if (pasta / compat.executable_name("scrcpy")).is_file():
                return pasta
    return None


def exit_message(tail: list[str], code: int | None) -> str:
    """Frase para o dono quando o scrcpy fecha sem ninguem pedir."""
    texto = "\n".join(tail).lower()
    for chave, frase in _EXIT_HINTS:
        if chave in texto:
            return frase
    erros = [linha for linha in tail if linha.startswith("ERROR")]
    detalhe = erros[-1] if erros else (tail[-1] if tail else "")
    base = "O espelho do scrcpy fechou"
    if code is not None:
        base += f" (codigo {code})"
    return f"{base}. {detalhe}".strip()


class ScrcpyManager:
    def __init__(self, scrcpy_path: str | None = None,
                 on_exit: Callable[[str, str], None] | None = None):
        self.scrcpy_path = scrcpy_path or self._locate_scrcpy()
        self.process: subprocess.Popen | None = None
        self.current_device_id: str | None = None
        self.on_exit = on_exit
        self.window_title: str | None = None
        self.embed = False
        self.control = True
        self._lock = threading.Lock()
        self._tail: deque[str] = deque(maxlen=TAIL_LINES)
        atexit.register(self.stop_mirror)

    def _locate_scrcpy(self) -> str | None:
        pasta = bundled_dir()
        if pasta is not None:
            return str(pasta / compat.executable_name("scrcpy"))
        return compat.find_tool("scrcpy")

    def is_available(self) -> bool:
        return self.scrcpy_path is not None and os.path.isfile(self.scrcpy_path)

    def is_running(self) -> bool:
        if self.process is not None:
            if self.process.poll() is None:
                return True
            self.process = None
            self.current_device_id = None
        return False

    @property
    def pid(self) -> int | None:
        proc = self.process
        return proc.pid if proc is not None and proc.poll() is None else None

    def build_command(
        self,
        device_id: str,
        title: str = "Mobile Recorder — Espelho Android",
        max_fps: int = 60,
        max_size: int = 1080,
        x: int | None = None,
        y: int | None = None,
        width: int = 380,
        height: int = 820,
        borderless: bool = True,
        always_on_top: bool = True,
        control: bool = True,
    ) -> list[str]:
        if not self.scrcpy_path:
            raise FileNotFoundError("Binário do scrcpy não encontrado.")

        cmd = [
            self.scrcpy_path,
            "-s",
            device_id,
            f"--window-title={title}",
            f"--max-fps={max_fps}",
            f"--max-size={max_size}",
            "--no-audio",
            f"--window-width={width}",
            f"--window-height={height}",
        ]
        if control:
            cmd.append("--stay-awake")
        else:
            # Com o controle desligado o scrcpy recusa --stay-awake.
            cmd.append("--no-control")

        if x is not None:
            cmd.append(f"--window-x={x}")
        if y is not None:
            cmd.append(f"--window-y={y}")
        if borderless:
            cmd.append("--window-borderless")
        if always_on_top:
            cmd.append("--always-on-top")

        return cmd

    def start_mirror(
        self,
        device_id: str,
        title: str = "Mobile Recorder — Espelho Android",
        max_fps: int = 60,
        max_size: int = 1080,
        x: int | None = None,
        y: int | None = None,
        width: int = 380,
        height: int = 820,
        borderless: bool = True,
        always_on_top: bool = True,
        control: bool = True,
        embed: bool = False,
        adb_path: str | None = None,
    ) -> bool:
        if not self.is_available():
            return False
        if embed:
            # Janela que o app do Windows vai pendurar dentro da dele.
            title = f"{EMBED_TITLE_PREFIX}{uuid.uuid4().hex[:12]}"
            x = y = OFFSCREEN
            borderless, always_on_top = True, False

        if self.is_running():
            if (
                not embed
                and self.current_device_id == device_id
                and getattr(self, "_last_pos", None) == (x, y, width, height, borderless, control)
            ):
                return True
            self.stop_mirror()

        cmd = self.build_command(
            device_id=device_id,
            title=title,
            max_fps=max_fps,
            max_size=max_size,
            x=x,
            y=y,
            width=width,
            height=height,
            borderless=borderless,
            always_on_top=always_on_top,
            control=control,
        )
        env = os.environ.copy()
        if adb_path:
            # O mesmo adb do motor: duas versoes do adb derrubam o servidor
            # uma da outra ("adb server version doesn't match").
            env["ADB"] = adb_path

        try:
            proc = subprocess.Popen(
                cmd,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                # DEVNULL de proposito: sem isto o filho herda o stdin do
                # motor, que e o canal JSON-RPC, e passa a consumir as
                # linhas do protocolo. O sintoma e a chamada seguinte nunca
                # responder — no app, janela travada sem erro.
                stdin=subprocess.DEVNULL,
                env=env,
                # Grupo proprio: o scrcpy abre um `adb shell` que segura o
                # servidor no aparelho; parar so o scrcpy deixava esse adb
                # orfao (e o servidor vivo) a cada troca de aparelho.
                **compat.new_process_group_kwargs(),
            )
            compat.track_process_group(proc)
        except Exception:
            self.process = None
            self.current_device_id = None
            return False
        with self._lock:
            self.process = proc
            self.current_device_id = device_id
            self.window_title = title
            self.embed = embed
            self.control = control
            self._last_pos = (x, y, width, height, borderless, control)
            self._tail = deque(maxlen=TAIL_LINES)
        threading.Thread(target=self._watch, args=(proc, device_id, self._tail), daemon=True,
                         name="mobaile-scrcpy-vigia").start()
        return True

    def _watch(self, proc: subprocess.Popen, device_id: str, tail: deque[str]) -> None:
        """Drena a saida (pipe cheio trava o scrcpy) e avisa se ele cair sozinho."""
        if proc.stdout is not None:
            try:
                for linha in iter(proc.stdout.readline, b""):
                    if not isinstance(linha, bytes):
                        break  # fluxo que nao e de bytes: nada a drenar
                    texto = linha.decode("utf-8", errors="replace").strip()
                    if texto:
                        tail.append(texto)
            except (OSError, ValueError):
                pass
        code = proc.wait()
        with self._lock:
            meu = self.process is proc
            if meu:
                self.process = None
                self.current_device_id = None
        if not meu or self.on_exit is None:
            return  # stop_mirror() pediu: nao e erro
        mensagem = exit_message(list(tail), code)
        logger.warning("scrcpy fechou sozinho: %s", mensagem)
        try:
            self.on_exit(device_id, mensagem)
        except Exception:
            logger.exception("Falha ao avisar o fim do scrcpy.")

    def stop_mirror(self):
        with self._lock:
            proc, self.process = self.process, None
            self.current_device_id = None
        if proc is not None:
            _stop_tree(proc)


def _stop_tree(proc: subprocess.Popen) -> None:
    """Para o scrcpy e o adb que ele abriu. Rapido: a Tela do aparelho troca de
    aparelho na hora, entao vai direto ao terminate da arvore e depois ao kill."""
    for step, prazo in (("terminate", 1.5), ("kill", 2.0)):
        try:
            if not compat.group_alive(proc):
                return
            compat.signal_process_group(proc, step)
        except ProcessLookupError:
            return
        except (OSError, ValueError) as exc:
            logger.debug("Degrau %s da parada do scrcpy falhou: %s", step, exc)
        try:
            proc.wait(timeout=prazo)
        except subprocess.TimeoutExpired:
            continue
        except Exception:
            return


class ScrcpyRecording:
    """`scrcpy --record` sem janela: grava direto no Mac, sem limite de tempo.

    Usado pela execução do projeto do dono (B1). Sem janela nem áudio, e sem
    repassar toque: só o vídeo. Para com SIGINT, para o MP4 fechar o índice.
    """

    def __init__(self, scrcpy_path: str, serial: str, target: Path) -> None:
        self.scrcpy_path = scrcpy_path
        self.serial = validate_device_id(serial)
        self.target = target
        self.warning: str | None = None
        # Epoch em que a gravação começou de fato (servidor conectado). A B4 usa
        # para alinhar os steps no vídeo.
        self.started_at: float | None = None
        self._process: subprocess.Popen | None = None
        # As últimas linhas de stdout e stderr, para explicar uma falha. Uma
        # thread por pipe drena: cheio, ele travaria o scrcpy no meio do vídeo.
        self._tail_lines: deque[str] = deque(maxlen=20)
        self._ready = threading.Event()
        self._drains: list[threading.Thread] = []

    def command(self) -> list[str]:
        return [self.scrcpy_path, "-s", self.serial, "--no-playback", "--no-window", "--no-audio",
                f"--record={self.target}"]

    def _drain(self, fluxo) -> None:
        for linha in iter(fluxo.readline, b""):
            texto = linha.decode("utf-8", errors="replace").strip()
            if not texto:
                continue
            self._tail_lines.append(texto)
            if RECORD_READY_MARKER in texto:
                self._ready.set()

    def start(self) -> None:
        """Sobe o scrcpy e espera o servidor conectar (até 5 s), e não um tempo fixo.

        Sem a linha do servidor no prazo, segue gravando com aviso: o começo
        da execução pode ter ficado fora do vídeo.
        """
        try:
            self._process = subprocess.Popen(
                self.command(), stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                **compat.interruptible_kwargs(),
            )
        except OSError as exc:
            raise EngineError(f"Não consegui iniciar o scrcpy: {exc}") from exc
        for fluxo in (self._process.stdout, self._process.stderr):
            if fluxo is not None:
                fio = threading.Thread(target=self._drain, args=(fluxo,), daemon=True, name="mobaile-run-scrcpy")
                fio.start()
                self._drains.append(fio)
        limite = time.monotonic() + RECORD_READY_TIMEOUT_S
        while not self._ready.wait(0.05):
            if self._process.poll() is not None:
                for fio in self._drains:
                    fio.join(1.0)
                if not self._ready.is_set():
                    raise EngineError(f"O scrcpy encerrou ao começar a gravar: {self._tail()}")
                break
            if time.monotonic() >= limite:
                self.warning = (f"O scrcpy não confirmou o início da gravação em {RECORD_READY_TIMEOUT_S:.0f} s; "
                                "o começo da execução pode ter ficado fora do vídeo.")
                logger.warning(self.warning)
                self.started_at = time.time()
                return
        # O servidor conectou; a folga cobre o primeiro quadro chegar ao arquivo.
        time.sleep(RECORD_READY_MARGIN_S)
        self.started_at = time.time()

    def _tail(self) -> str:
        return self._tail_lines[-1] if self._tail_lines else ""

    def stop(self) -> Path | None:
        processo = self._process
        if processo is None:
            return None
        if processo.poll() is None:
            try:
                compat.interrupt_process(processo)
                processo.wait(timeout=RECORD_CLOSE_S)
            except subprocess.TimeoutExpired:
                logger.warning("scrcpy não fechou o vídeo em %.0f s; encerrando à força.", RECORD_CLOSE_S)
                processo.kill()
                processo.wait(timeout=5)
        for fio in self._drains:
            fio.join(1.0)
        self._process = None
        if self.target.exists() and self.target.stat().st_size > 0:
            return self.target
        self.warning = f"O scrcpy não gravou o vídeo. {self._tail()}".strip()
        return None
