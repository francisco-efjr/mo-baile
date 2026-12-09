"""Tela do iPhone fisico sem WebDriverAgent (3.31.0).

O espelho do iOS dependia do MJPEG do WDA, e o WDA so roda assinado com o
Apple ID da pessoa. Para so EXIBIR a tela isso nao e preciso: o servico de
captura de tela do Instruments (`com.apple.instruments.server.services.screenshot`)
responde pelo mesmo tunel de desenvolvedor que monta a DDI, sem assinatura.

Como no resto do iOS por cabo (ADR 0004 e 0010), o pymobiledevice3 (GPL) so e
importado no processo filho (`python -m mobaile.adapters.ios_screen stream`).
O filho abre o tunel uma vez e devolve imagens em sequencia pelo stdout, em
quadros binarios:

    b"S" + tamanho(4 bytes, big-endian) + JSON   -> estado ({"status": "ready"} ou {"error": "..."})
    b"F" + tamanho(4 bytes, big-endian) + PNG    -> uma imagem da tela

O motor guarda so a imagem mais recente; o espelho le dela como le do MJPEG.
Precisa do Modo de desenvolvedor ligado (a DDI e montada sozinha).
"""

from __future__ import annotations

import argparse
import asyncio
import json
import logging
import signal
import struct
import subprocess
import sys
import threading
import time
from collections.abc import Callable
from typing import Any, BinaryIO

from mobaile import compat
from mobaile.adapters import ios_device_log
from mobaile.domain.errors import AdapterError
from mobaile.security import validate_device_id

logger = logging.getLogger(__name__)

MODULE = "mobaile.adapters.ios_screen"
# Intervalo minimo entre capturas no filho. O iPhone leva de 100 a 400 ms por
# imagem; abaixo disso so esquenta o aparelho.
DEFAULT_INTERVAL_S = 0.15
MAX_FRAME_BYTES = 32 * 1024 * 1024

_FRIENDLY = {
    "DeveloperModeIsNotEnabledError": "Ligue o Modo de desenvolvedor no iPhone (Ajustes > Privacidade e Seguranca) para exibir a tela.",
    "DeviceHasPasscodeSetError": "Ligue o Modo de desenvolvedor no iPhone (Ajustes > Privacidade e Seguranca) para exibir a tela.",
    "PasswordRequiredError": "Desbloqueie o iPhone e tente de novo.",
    "NotPairedError": "O iPhone nao confia neste computador. Toque em \"Confiar\" no iPhone.",
    "NoDeviceConnectedError": "O iPhone nao esta conectado pelo cabo.",
    "DeviceNotFoundError": "O iPhone escolhido nao esta mais conectado.",
    "ConnectionFailedToUsbmuxdError": "Nao foi possivel falar com o servico da Apple (Apple Mobile Device Service).",
}


def stream_command(udid: str, interval: float = DEFAULT_INTERVAL_S) -> list[str]:
    return [sys.executable, "-m", MODULE, "stream", udid, "--interval", f"{interval:.3f}"]


def friendly_error(nome: str, mensagem: str = "") -> str:
    texto = _FRIENDLY.get(nome)
    if texto:
        return texto
    if "developer mode" in mensagem.lower():
        return _FRIENDLY["DeveloperModeIsNotEnabledError"]
    return f"Nao foi possivel ler a tela do iPhone ({nome}). {mensagem}".strip()


def read_message(stream: BinaryIO) -> tuple[bytes, bytes] | None:
    """Le um quadro do filho. None no fim do fluxo (filho saiu)."""
    cabeca = _read_exact(stream, 5)
    if cabeca is None:
        return None
    tipo, tamanho = cabeca[:1], struct.unpack(">I", cabeca[1:])[0]
    if tamanho > MAX_FRAME_BYTES:
        raise ValueError(f"Quadro grande demais: {tamanho} bytes")
    corpo = _read_exact(stream, tamanho)
    if corpo is None:
        return None
    return tipo, corpo


def _read_exact(stream: BinaryIO, n: int) -> bytes | None:
    partes, falta = [], n
    while falta:
        bloco = stream.read(falta)
        if not bloco:
            return None
        partes.append(bloco)
        falta -= len(bloco)
    return b"".join(partes)


def write_message(stream: BinaryIO, tipo: bytes, corpo: bytes) -> None:
    stream.write(tipo + struct.pack(">I", len(corpo)) + corpo)
    stream.flush()


SNAPSHOT_TIMEOUT_S = 40.0


def snapshot_command(udid: str) -> list[str]:
    return [sys.executable, "-m", MODULE, "snapshot", udid]


def snapshot(udid: str, timeout: float = SNAPSHOT_TIMEOUT_S,
             command: Callable[[str], list[str]] = snapshot_command) -> bytes:
    """Uma imagem da tela do iPhone (PNG), pelo mesmo filho do espelho.

    Usada pelo guia do AirPlay (3.33.0): o dono abre cada tela no iPhone e o
    Mo baile guarda a imagem real. O túnel leva alguns segundos para abrir.
    """
    if not ios_device_log.is_available():
        raise AdapterError("pymobiledevice3 nao esta instalado.", detail=ios_device_log.INSTALL_HINT)
    device = validate_device_id(udid)
    proc = subprocess.Popen(
        command(device), stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL,
        env=ios_device_log._child_env(), **compat.new_process_group_kwargs(),
    )
    compat.track_process_group(proc)
    resultado: dict[str, Any] = {}

    def ler() -> None:
        try:
            while True:
                msg = read_message(proc.stdout)  # type: ignore[arg-type]
                if msg is None:
                    return
                tipo, corpo = msg
                if tipo == b"F":
                    resultado["png"] = corpo
                    return
                if tipo == b"S":
                    dados = json.loads(corpo.decode("utf-8", "replace") or "{}")
                    if dados.get("error"):
                        resultado["erro"] = str(dados["error"])
                        return
        except (OSError, ValueError) as exc:
            resultado["erro"] = str(exc)

    leitor = threading.Thread(target=ler, daemon=True, name="mobaile-ios-foto")
    leitor.start()
    leitor.join(timeout)
    _stop_child(proc)
    if proc.stdout:
        try:
            proc.stdout.close()
        except (OSError, ValueError, RuntimeError):
            pass
    if "png" in resultado:
        return resultado["png"]
    if "erro" in resultado:
        raise AdapterError(resultado["erro"])
    raise AdapterError("O iPhone nao entregou a imagem da tela a tempo. Confira o cabo e se ele esta desbloqueado.")


class IOSScreenCapture:
    """Mantem o filho que captura a tela e guarda a imagem mais recente."""

    def __init__(self, on_error: Callable[[str], None] | None = None,
                 command: Callable[[str], list[str]] = stream_command) -> None:
        self._on_error = on_error
        self._command = command
        self._lock = threading.Lock()
        self._proc: subprocess.Popen | None = None
        self._thread: threading.Thread | None = None
        self._latest: bytes | None = None
        self._seq = 0
        self.device_id: str | None = None
        self.error: str | None = None
        self.ready = False

    def start(self, udid: str) -> None:
        if not ios_device_log.is_available():
            raise AdapterError("pymobiledevice3 nao esta instalado.", detail=ios_device_log.INSTALL_HINT)
        device = validate_device_id(udid)
        self.stop()
        proc = subprocess.Popen(
            self._command(device),
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            stdin=subprocess.DEVNULL,  # o stdin do motor e o canal JSON-RPC
            env=ios_device_log._child_env(),
            **compat.new_process_group_kwargs(),
        )
        compat.track_process_group(proc)
        with self._lock:
            self._proc, self.device_id = proc, device
            self._latest, self._seq, self.error, self.ready = None, 0, None, False
        self._thread = threading.Thread(target=self._read, args=(proc,), daemon=True,
                                        name="mobaile-ios-tela")
        self._thread.start()

    def is_running(self) -> bool:
        with self._lock:
            return self._proc is not None and self._proc.poll() is None

    def latest(self) -> tuple[bytes, int] | None:
        with self._lock:
            return None if self._latest is None else (self._latest, self._seq)

    def stop(self) -> None:
        with self._lock:
            proc, self._proc = self._proc, None
        if proc is None:
            return
        _stop_child(proc)
        if proc.stdout:
            try:
                proc.stdout.close()
            except (OSError, ValueError, RuntimeError):
                pass
        thread = self._thread
        if thread is not None and thread is not threading.current_thread():
            thread.join(timeout=2.0)

    def _read(self, proc: subprocess.Popen) -> None:
        erro: str | None = None
        try:
            while True:
                msg = read_message(proc.stdout)  # type: ignore[arg-type]
                if msg is None:
                    break
                tipo, corpo = msg
                if tipo == b"F":
                    with self._lock:
                        if self._proc is not proc:
                            return
                        self._latest = corpo
                        self._seq += 1
                elif tipo == b"S":
                    dados = json.loads(corpo.decode("utf-8", "replace") or "{}")
                    if dados.get("status") == "ready":
                        self.ready = True
                    elif dados.get("error"):
                        erro = str(dados["error"])
        except (OSError, ValueError) as exc:
            logger.debug("Leitura da tela do iPhone parou: %s", exc)
        with self._lock:
            ainda_e_meu = self._proc is proc
        if not ainda_e_meu:
            return  # stop() pediu: nao e erro
        if erro is None:
            erro = "A leitura da tela do iPhone parou. Confira o cabo e se o iPhone esta desbloqueado."
        self.error = erro
        logger.warning("Tela do iPhone: %s", erro)
        if self._on_error is not None:
            try:
                self._on_error(erro)
            except Exception:
                logger.exception("Falha ao avisar o erro da tela do iPhone.")


def _stop_child(proc: subprocess.Popen) -> None:
    for step, prazo in compat.STOP_LADDER:
        if proc.poll() is not None:
            return
        try:
            compat.signal_process_group(proc, step)
        except ProcessLookupError:
            return
        except OSError as exc:
            logger.debug("Degrau %s da parada falhou: %s", step, type(exc).__name__)
        try:
            proc.wait(timeout=prazo)
            return
        except subprocess.TimeoutExpired:
            continue


# ---------------------------------------------------------------- processo filho


def _interrupt_on_break() -> None:
    sigbreak = getattr(signal, "SIGBREAK", None)
    if sigbreak is None:
        return

    def tratar(_signum, _frame) -> None:
        raise KeyboardInterrupt

    try:
        signal.signal(sigbreak, tratar)
    except (OSError, ValueError):
        pass


async def _provider(udid: str, pilha: Any) -> Any:
    """Lockdown no iOS < 17; tunel userspace (sem administrador) no 17+."""
    from pymobiledevice3.lockdown import create_using_usbmux

    lockdown = await create_using_usbmux(serial=udid, autopair=False)
    versao = str(getattr(lockdown, "product_version", "") or "0")
    try:
        maior = int(versao.split(".")[0])
    except ValueError:
        maior = 0
    if maior < 17:
        return lockdown
    from pymobiledevice3.remote.userspace_tunnel import UserspaceRsdTunnel

    return await pilha.enter_async_context(UserspaceRsdTunnel(serial=udid))


async def _montar_ddi(provider: Any) -> None:
    """Monta a imagem de desenvolvedor quando falta (melhor esforco)."""
    try:
        from pymobiledevice3.services.mobile_image_mounter import auto_mount

        await auto_mount(provider)
    except Exception as exc:  # ja montada, ou o erro aparece na captura
        if type(exc).__name__ == "DeveloperModeIsNotEnabledError":
            raise
        logging.getLogger(MODULE).debug("auto_mount: %r", exc)


async def _stream(udid: str, interval: float, out: BinaryIO, once: bool = False) -> None:
    from contextlib import AsyncExitStack

    from pymobiledevice3.services.dvt.instruments.dvt_provider import DvtProvider
    from pymobiledevice3.services.dvt.instruments.screenshot import Screenshot

    async with AsyncExitStack() as pilha:
        provider = await _provider(udid, pilha)
        await _montar_ddi(provider)
        dvt = await pilha.enter_async_context(DvtProvider(provider))
        shot = await pilha.enter_async_context(Screenshot(dvt))
        write_message(out, b"S", json.dumps({"status": "ready"}).encode())
        while True:
            inicio = time.monotonic()
            png = await shot.get_screenshot()
            write_message(out, b"F", bytes(png))
            if once:
                return
            resto = interval - (time.monotonic() - inicio)
            if resto > 0:
                await asyncio.sleep(resto)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog=MODULE)
    sub = parser.add_subparsers(dest="command", required=True)
    st = sub.add_parser("stream")
    st.add_argument("udid")
    st.add_argument("--interval", type=float, default=DEFAULT_INTERVAL_S)
    snap = sub.add_parser("snapshot")
    snap.add_argument("udid")
    args = parser.parse_args(argv)
    out = sys.stdout.buffer

    if not ios_device_log.is_available():
        write_message(out, b"S", json.dumps({"error": "pymobiledevice3 nao esta instalado."}).encode())
        return 1
    _interrupt_on_break()
    ios_device_log.use_selector_loop_on_windows()
    logging.basicConfig(level=logging.WARNING, stream=sys.stderr)
    try:
        if args.command == "snapshot":
            asyncio.run(_stream(args.udid, 0.0, out, once=True))
        else:
            asyncio.run(_stream(args.udid, max(0.0, args.interval), out))
    except KeyboardInterrupt:
        return 0
    except (BrokenPipeError, OSError) as exc:
        if isinstance(exc, BrokenPipeError):
            return 0
        _safe_error(out, friendly_error(type(exc).__name__, str(exc)))
        return 1
    except Exception as exc:
        _safe_error(out, friendly_error(type(exc).__name__, str(exc)))
        return 1
    return 0


def _safe_error(out: BinaryIO, mensagem: str) -> None:
    try:
        write_message(out, b"S", json.dumps({"error": mensagem}, ensure_ascii=False).encode())
    except OSError:
        pass


if __name__ == "__main__":
    raise SystemExit(main())
