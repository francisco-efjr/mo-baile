"""
Processos filhos dos Logs do aparelho (3.34.0).
-----------------------------------------------
Duas formas de filho, as duas com o mesmo cuidado de sempre: stdin em DEVNULL
(o stdin do motor e o canal JSON-RPC), grupo de processo proprio e rastreado
(`compat.new_process_group_kwargs` + `compat.track_process_group`) e parada da
arvore inteira, igual ao scrcpy.

- `LineStream`: filho de vida longa (log ao vivo). Uma thread le o stdout,
  passa cada linha ao `parse` e entrega os registros ao `sink`; outra drena o
  stderr para explicar uma falha. `wait_ready` espera o filho dizer que
  conectou (ou cair, ou ficar quieto e vivo, quando `ready_if_alive`).
- `run_lines`: filho de uma tacada (lista de falhas, coleta do arquivo de log,
  bugreport). Le linha a linha com prazo e cancelamento.
"""

from __future__ import annotations

import logging
import queue
import subprocess
import threading
import time
from collections import deque
from collections.abc import Callable
from typing import Any

from mobaile import compat
from mobaile.domain.errors import AdapterError, ToolNotFoundError

logger = logging.getLogger(__name__)

# (tipo, dado): ("ready", None), ("error", "texto"), ("entry", {...}) ou None.
Parsed = tuple[str, Any] | None


def stop_tree(proc: subprocess.Popen) -> None:
    """Para o filho e o que ele abriu: terminate da arvore, depois kill."""
    for step, prazo in (("terminate", 1.5), ("kill", 2.0)):
        try:
            if not compat.group_alive(proc):
                return
            compat.signal_process_group(proc, step)
        except ProcessLookupError:
            return
        except (OSError, ValueError) as exc:
            logger.debug("Degrau %s da parada do filho falhou: %s", step, exc)
        try:
            proc.wait(timeout=prazo)
        except subprocess.TimeoutExpired:
            continue
        except Exception:
            return


def spawn(cmd: list[str], env: dict[str, str] | None = None) -> subprocess.Popen:
    try:
        proc = subprocess.Popen(
            cmd,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            stdin=subprocess.DEVNULL,
            text=True,
            encoding="utf-8",
            errors="replace",
            bufsize=1,
            env=env,
            **compat.new_process_group_kwargs(),
        )
    except FileNotFoundError as exc:
        raise ToolNotFoundError(f"Ferramenta nao encontrada: {cmd[0]}", detail=str(exc)) from exc
    except OSError as exc:
        raise AdapterError(f"Nao foi possivel iniciar {cmd[0]}: {exc}") from exc
    compat.track_process_group(proc)
    return proc


def _drain(pipe, tail: deque[str]) -> None:
    try:
        for line in iter(pipe.readline, ""):
            line = line.strip()
            if line:
                tail.append(line[-500:])
    except (OSError, ValueError):
        pass


class LineStream:
    """Filho de vida longa que entrega registros linha a linha."""

    def __init__(self, cmd: list[str], parse: Callable[[str], Parsed],
                 sink: Callable[[LineStream, list[dict[str, Any]]], None],
                 on_exit: Callable[[LineStream, str | None], None],
                 env: dict[str, str] | None = None, name: str = "devlog") -> None:
        self.cmd = cmd
        self._parse = parse
        self._sink = sink
        self._on_exit = on_exit
        self._env = env
        self.name = name
        self.proc: subprocess.Popen | None = None
        self.ready = threading.Event()
        self.exited = threading.Event()
        self.stopping = False
        self.error: str | None = None
        self.stderr_tail: deque[str] = deque(maxlen=20)

    def start(self) -> None:
        self.proc = spawn(self.cmd, self._env)
        threading.Thread(target=self._read, daemon=True, name=f"mobaile-{self.name}").start()
        if self.proc.stderr is not None:
            threading.Thread(target=_drain, args=(self.proc.stderr, self.stderr_tail), daemon=True,
                             name=f"mobaile-{self.name}-err").start()

    def wait_ready(self, timeout: float, ready_if_alive: bool = False) -> bool:
        """Conectou? Falso se o filho caiu ou mandou erro antes de ficar pronto."""
        fim = time.monotonic() + timeout
        while time.monotonic() < fim:
            if self.ready.is_set():
                return True
            if self.exited.is_set() or self.error:
                return False
            time.sleep(0.05)
        if self.ready.is_set():
            return True
        return bool(ready_if_alive and not self.exited.is_set() and not self.error)

    def failure(self) -> str:
        if self.error:
            return self.error
        if self.stderr_tail:
            return self.stderr_tail[-1]
        return "O processo encerrou sem explicar."

    def stop(self) -> None:
        self.stopping = True
        if self.proc is not None:
            stop_tree(self.proc)
            for pipe in (self.proc.stdout, self.proc.stderr):
                try:
                    if pipe:
                        pipe.close()
                except OSError:
                    pass

    def _read(self) -> None:
        proc = self.proc
        try:
            if proc and proc.stdout:
                for line in iter(proc.stdout.readline, ""):
                    if self.stopping:
                        break
                    try:
                        parsed = self._parse(line)
                    except Exception as exc:  # linha estranha nunca derruba a leitura
                        logger.debug("Linha do log ignorada: %s", exc)
                        continue
                    if parsed is None:
                        continue
                    kind, data = parsed
                    if kind == "entry":
                        self.ready.set()
                        self._sink(self, [data])
                    elif kind == "ready":
                        self.ready.set()
                    elif kind == "error":
                        self.error = str(data)
        except (OSError, ValueError):
            pass
        finally:
            if proc is not None:
                try:
                    proc.wait(timeout=2)
                except Exception:
                    pass
            self.exited.set()
            if not self.stopping:
                self._on_exit(self, self.error)


def run_lines(cmd: list[str], on_line: Callable[[str], None], *, timeout: float,
              check_cancelled: Callable[[], None] | None = None,
              env: dict[str, str] | None = None) -> tuple[int, list[str]]:
    """Roda um filho ate o fim, passando cada linha do stdout a `on_line`.

    Devolve (codigo de saida, ultimas linhas do stderr). Estourou o prazo ou
    `check_cancelled` levantou: para a arvore e repassa o erro.
    """
    proc = spawn(cmd, env)
    linhas: queue.Queue[str | None] = queue.Queue()
    tail: deque[str] = deque(maxlen=20)

    def ler() -> None:
        try:
            if proc.stdout:
                for line in iter(proc.stdout.readline, ""):
                    linhas.put(line)
        except (OSError, ValueError):
            pass
        finally:
            linhas.put(None)

    threading.Thread(target=ler, daemon=True, name="mobaile-devlog-run").start()
    if proc.stderr is not None:
        threading.Thread(target=_drain, args=(proc.stderr, tail), daemon=True, name="mobaile-devlog-run-err").start()
    fim = time.monotonic() + timeout
    try:
        while True:
            if check_cancelled is not None:
                check_cancelled()
            if time.monotonic() > fim:
                raise AdapterError("A operacao no aparelho passou do tempo e foi interrompida.")
            try:
                line = linhas.get(timeout=0.25)
            except queue.Empty:
                continue
            if line is None:
                break
            on_line(line)
    except BaseException:
        stop_tree(proc)
        raise
    try:
        rc = proc.wait(timeout=5)
    except subprocess.TimeoutExpired:
        stop_tree(proc)
        rc = proc.returncode if proc.returncode is not None else -1
    time.sleep(0.05)  # o dreno do stderr termina de ler
    return rc, list(tail)
