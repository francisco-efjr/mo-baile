"""
Rede do iPhone fisico por cabo, pelo `pcapd` do proprio aparelho.
-----------------------------------------------------------------
O iOS tem um servico de captura de pacotes (`com.apple.pcapd`, o mesmo do
`rvictl` do Xcode). O pymobiledevice3 fala com ele pelo usbmuxd, no Windows e
no Mac: nao precisa de jailbreak, de Modo de Desenvolvedor, de certificado nem
de proxy, e pinning nao atrapalha, porque nada e interceptado. O preco: HTTPS
continua cifrado. Da para ver com quem o app fala (SNI, DNS, IP e porta),
quanto trafega e quando, nao o conteudo.

O pymobiledevice3 e GPL e nunca e importado no motor. A captura roda num
processo filho (`python -m mobaile.adapters.ios_pcap capture <udid> --out F`),
que grava um pcapng sem buffer; o motor le esse arquivo aos pedacos com um
leitor proprio (`pcapng_reader`, MIT) numa thread, sem segurar o laco do RPC.

Protocolo do filho, uma linha JSON por mensagem no stdout: primeiro
`{"status": "ready"}` (servico aberto no aparelho) ou `{"error": "..."}`.
Depois so pacotes no arquivo.

Cada conexao encerrada (ou parada ha um minuto) vira um `NetworkEvent` no
mesmo canal do proxy (`proxy.event`), como um tunel: `is_tunnel` verdadeiro,
`protocol` igual a `"pcap"` para o front saber a origem, bytes de subida e de
descida em `request_bytes` e `response_bytes`. O retrato completo, com as
conexoes ainda abertas e os nomes do DNS, sai em `ios_pcap.summary`.

O arquivo fica na pasta dos logs do motor (`ios-pcap/`), 0600, e abre no
Wireshark. Guarda o trafego cru do aparelho: HTTP sem TLS vai inteiro.
"""

from __future__ import annotations

import argparse
import asyncio
import datetime
import json
import logging
import os
import signal
import subprocess
import sys
import threading
import time
from collections.abc import Callable
from pathlib import Path
from typing import Any

from mobaile import compat
from mobaile.adapters import ios_device_log
from mobaile.adapters.pcapng_reader import (
    Connection,
    ConnectionTable,
    PcapngError,
    PcapngReader,
    decode_packet,
)
from mobaile.domain.errors import AdapterError, InvalidInputError
from mobaile.domain.models import NetworkEvent
from mobaile.security import logs_dir, validate_device_id

logger = logging.getLogger(__name__)

MODULE = "mobaile.adapters.ios_pcap"
CAPTURE_DIR = "ios-pcap"
KEEP_CAPTURES = 10
READY_TIMEOUT_S = 20.0
POLL_INTERVAL_S = 1.0
IDLE_S = 60.0
READ_CHUNK = 4 * 1024 * 1024
SOURCE = "pcap"


def capture_dir() -> Path:
    """Pasta das capturas. Levanta `OSError` se a pasta dos logs for recusada."""
    base = logs_dir() / CAPTURE_DIR
    if compat.is_link_like(base):
        raise OSError(f"Pasta de capturas recusada (link): {base}")
    base.mkdir(mode=0o700, exist_ok=True)
    if compat.is_link_like(base) or not base.is_dir():
        raise OSError(f"Pasta de capturas recusada: {base}")
    compat.chmod(base, 0o700)
    return base


def capture_command(udid: str, out: Path) -> list[str]:
    return [sys.executable, "-m", MODULE, "capture", udid, "--out", str(out)]


def popen_kwargs() -> dict[str, Any]:
    """Filho em grupo proprio: e o que deixa parar limpo no Windows (CTRL_BREAK)."""
    return {"env": ios_device_log._child_env(), "encoding": "utf-8", "errors": "replace",
            **compat.new_process_group_kwargs()}


def _new_capture_file(udid: str) -> Path:
    """Cria o arquivo vazio, 0600, sem seguir link; o filho so o reescreve."""
    pasta = capture_dir()
    stamp = datetime.datetime.now().strftime("%Y%m%d-%H%M%S")
    seguro = "".join(ch for ch in udid if ch.isalnum())[:12] or "iphone"
    caminho = pasta / f"{stamp}-{seguro}.pcapng"
    n = 1
    while caminho.exists():
        n += 1
        caminho = pasta / f"{stamp}-{seguro}-{n}.pcapng"
    fd = compat.open_no_follow(caminho, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    compat.fchmod(fd, 0o600)
    os.close(fd)
    _prune(pasta, keep=caminho)
    return caminho


def _prune(pasta: Path, keep: Path) -> None:
    """Fica com as `KEEP_CAPTURES` capturas mais novas."""
    antigas = sorted((p for p in pasta.glob("*.pcapng") if p != keep and not compat.is_link_like(p)),
                     key=lambda p: p.stat().st_mtime, reverse=True)
    for velho in antigas[KEEP_CAPTURES - 1 :]:
        try:
            velho.unlink()
        except OSError:
            logger.debug("Nao apaguei a captura antiga %s.", velho.name)


def connection_event(table: ConnectionTable, conn: Connection, next_id: Callable[[], int]) -> NetworkEvent:
    """Conexao vista no pcap no formato que o front ja desenha (um tunel)."""
    host = table.host_of(conn)
    port = conn.server[1]
    scheme = {"TLS": "https", "QUIC": "quic"}.get(conn.kind, conn.transport.lower())
    url = f"{scheme}://{host}:{port}" if ":" not in host else f"{scheme}://[{host}]:{port}"
    started = conn.first_seen or time.time()
    detalhes = {"Origem": "pcap (iPhone por cabo)", "IP": conn.server[0]}
    if conn.process:
        detalhes["Processo"] = conn.process + (f" ({conn.pid})" if conn.pid is not None else "")
    if conn.sni:
        detalhes["SNI"] = conn.sni
    dns = table.connection_dict(conn)["dns_name"]
    if dns:
        detalhes["DNS"] = dns
    resumo = (f"Pacotes do iPhone ({conn.packets}): {conn.bytes_up} bytes enviados, "
              f"{conn.bytes_down} bytes recebidos.")
    if conn.kind in ("TLS", "QUIC"):
        resumo += " Conteúdo cifrado: o pcap mostra com quem o app fala, não o que diz."
    return NetworkEvent(
        id=next_id(),
        timestamp=started,
        time_str=datetime.datetime.fromtimestamp(started).strftime("%H:%M:%S.%f")[:-3],
        method="CONNECT" if conn.transport == "TCP" else "UDP",
        url=url,
        host=host,
        path=f":{port}",
        status_code=200,
        status_text="Conexão encerrada" if conn.closed else "Conexão observada",
        request_headers=detalhes,
        response_body=resumo,
        duration_ms=max(0.0, (conn.last_seen - conn.first_seen) * 1000.0),
        protocol=SOURCE,
        is_tunnel=True,
        error="Conexão reiniciada (RST)" if conn.reset else None,
        request_bytes=conn.bytes_up,
        response_bytes=conn.bytes_down,
    )


class IOSPcapCapture:
    """Liga e desliga a captura e mantem o resumo das conexoes."""

    def __init__(self, emit: Callable[[NetworkEvent], None], next_id: Callable[[], int], *,
                 poll_interval: float = POLL_INTERVAL_S, idle_s: float = IDLE_S) -> None:
        self._emit = emit
        self._next_id = next_id
        self._poll_interval = poll_interval
        self._idle_s = idle_s
        # `_lock` protege o estado lido pelo resumo; `_transition` serializa
        # start e stop inteiros, para dois `start` nunca subirem dois filhos.
        self._lock = threading.RLock()
        self._transition = threading.Lock()
        self._proc: subprocess.Popen | None = None
        self._threads: list[threading.Thread] = []
        # Cada sessao tem o seu numero e os seus eventos: thread de sessao
        # antiga que acorda atrasada nao mexe no estado da nova.
        self._generation = 0
        self._stop = threading.Event()
        self._ready = threading.Event()
        self._running = False
        self._session_open = False  # falta a entrega final das conexoes
        self._error: str | None = None
        self._offset = 0
        self._reader = PcapngReader()
        self._table = ConnectionTable()
        self.device_id: str | None = None
        self.file: Path | None = None
        self.started_at: float | None = None

    def is_running(self) -> bool:
        return self._running

    # ---------------------------------------------------------- ciclo

    def start(self, udid: str, process: str | None = None) -> dict[str, Any]:
        with self._transition:
            return self._start(udid, process)

    def _start(self, udid: str, process: str | None) -> dict[str, Any]:
        if self._running:
            return self.summary(limit=0)
        if not udid:
            raise InvalidInputError("UDID do iPhone nao informado.")
        if not ios_device_log.is_available():
            raise AdapterError("pymobiledevice3 nao esta instalado.", detail=ios_device_log.INSTALL_HINT)
        device = validate_device_id(udid)
        # Sessao anterior que morreu sozinha ainda pode ter conexoes a entregar.
        self._stop_locked()
        try:
            arquivo = _new_capture_file(device)
        except OSError as exc:
            raise AdapterError("Nao foi possivel criar o arquivo da captura.", detail=str(exc)) from exc
        stop_event, ready_event = threading.Event(), threading.Event()
        with self._lock:
            self._generation += 1
            generation = self._generation
            self._stop, self._ready = stop_event, ready_event
            self.device_id = device
            self.file = arquivo
            self.started_at = time.time()
            self._offset = 0
            self._reader = PcapngReader()
            self._table = ConnectionTable(process_filter=process)
            self._error = None
        proc = subprocess.Popen(
            capture_command(device, arquivo),
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            stdin=subprocess.DEVNULL,  # o stdin do motor e o canal JSON-RPC
            text=True,
            bufsize=1,
            **popen_kwargs(),
        )
        compat.track_process_group(proc)
        with self._lock:
            self._proc = proc
            self._running = True
            self._session_open = True
        self._threads = [
            threading.Thread(target=self._read_child, args=(proc, generation, stop_event, ready_event),
                             daemon=True, name="mobaile-ios-pcap-filho"),
            threading.Thread(target=self._follow_file, args=(stop_event,), daemon=True,
                             name="mobaile-ios-pcap-leitura"),
        ]
        for thread in self._threads:
            thread.start()
        if not ready_event.wait(READY_TIMEOUT_S) or self._error:
            error = self._error or "O iPhone nao abriu a captura de pacotes a tempo."
            self._stop_locked()
            self._error = error
            raise AdapterError(error)
        return self.summary(limit=0)

    def stop(self) -> dict[str, Any]:
        """Para o filho com a escada do `compat` e entrega o que faltava."""
        with self._transition:
            self._stop_locked()
        return self.summary(limit=0)

    def _stop_locked(self) -> None:
        self._stop.set()
        with self._lock:
            proc, self._proc = self._proc, None
        if proc is not None:
            _stop_child(proc)
        for thread in self._threads:
            if thread.is_alive() and thread is not threading.current_thread():
                thread.join(timeout=3.0)
        self._threads = []
        if proc is not None:
            # So agora: fechar o pipe com o leitor ainda no `readline` pode travar.
            _close_stdout(proc)
        with self._lock:
            self._running = False
            final = self._session_open
            self._session_open = False
        if final:
            self._drain(final=True)

    # ---------------------------------------------------------- threads

    def _read_child(self, proc: subprocess.Popen, generation: int, stop_event: threading.Event,
                    ready_event: threading.Event) -> None:
        def mesma_sessao() -> bool:
            return generation == self._generation

        try:
            if proc.stdout:
                for line in iter(proc.stdout.readline, ""):
                    try:
                        payload = json.loads(line)
                    except json.JSONDecodeError:
                        continue
                    if payload.get("status") == "ready":
                        ready_event.set()
                    elif "error" in payload:
                        with self._lock:
                            if mesma_sessao():
                                self._error = str(payload["error"])
                        ready_event.set()
        except (OSError, ValueError):
            pass
        finally:
            parada_pedida = stop_event.is_set()
            if not parada_pedida:
                # O filho morreu sozinho (cabo puxado, aparelho bloqueado):
                # recolhe o processo e para a leitura do arquivo desta sessao.
                try:
                    proc.wait(timeout=5.0)
                except subprocess.TimeoutExpired:
                    pass
                _close_stdout(proc)
                stop_event.set()
            with self._lock:
                if mesma_sessao():
                    if not ready_event.is_set():
                        self._error = self._error or "A captura do iPhone encerrou inesperadamente."
                    elif not parada_pedida:
                        self._error = self._error or "A captura do iPhone parou sozinha."
                    if not parada_pedida:
                        self._running = False
                        if self._proc is proc:
                            self._proc = None
            ready_event.set()

    def _follow_file(self, stop_event: threading.Event) -> None:
        while not stop_event.wait(self._poll_interval):
            self._drain(final=False)

    def _drain(self, final: bool) -> None:
        """Le o que o filho gravou desde a ultima vez e entrega as conexoes prontas."""
        with self._lock:
            arquivo = self.file
            if arquivo is None:
                return
            try:
                with open(arquivo, "rb") as fh:
                    fh.seek(self._offset)
                    while True:
                        chunk = fh.read(READ_CHUNK)
                        if not chunk:
                            break
                        self._offset += len(chunk)
                        self._ingest(chunk)
            except OSError as exc:
                logger.debug("Leitura da captura falhou: %s", type(exc).__name__)
            prontas = self._table.take_finished(idle_s=self._idle_s, everything=final)
            eventos = [connection_event(self._table, conn, self._next_id) for conn in prontas]
        for evento in eventos:
            try:
                self._emit(evento)
            except Exception:
                logger.exception("Falha ao entregar conexao do pcap.")

    def _ingest(self, chunk: bytes) -> None:
        if self._reader.broken:
            return
        try:
            pacotes = self._reader.feed(chunk)
        except PcapngError as exc:
            self._error = f"Arquivo da captura ilegivel: {exc}"
            return
        agora = time.time()
        for pacote in pacotes:
            decoded = decode_packet(pacote)
            if decoded is None:
                self._table.ignored += 1
                continue
            self._table.add(decoded, now=agora)

    # ---------------------------------------------------------- consulta

    def summary(self, limit: int = 500, refresh: bool = False) -> dict[str, Any]:
        if refresh and self._running:
            self._drain(final=False)
        with self._lock:
            table = self._table
            return {
                "running": self._running,
                "device_id": self.device_id,
                "file": str(self.file) if self.file else None,
                "process_filter": table.process_filter,
                "started_at": self.started_at,
                "packets": table.packets,
                "bytes": table.bytes,
                "ignored_packets": table.ignored,
                "pending_bytes": self._reader.pending_bytes,
                "error": self._error,
                "connections": table.connections(limit) if limit else [],
                "dns": table.dns(limit) if limit else [],
            }


def _stop_child(proc: subprocess.Popen) -> None:
    """Interrompe, termina e por fim mata o grupo, como o resto do motor.

    So desiste da escada quando o grupo ja acabou: sem permissao para um
    degrau, tenta o seguinte.
    """
    for step, prazo in compat.STOP_LADDER:
        if proc.poll() is not None:
            return
        try:
            compat.signal_process_group(proc, step)
        except ProcessLookupError:
            return
        except OSError as exc:  # PermissionError inclusive
            logger.debug("Degrau %s da parada falhou: %s", step, type(exc).__name__)
        try:
            proc.wait(timeout=prazo)
            return
        except subprocess.TimeoutExpired:
            continue


def _close_stdout(proc: subprocess.Popen) -> None:
    if proc.stdout:
        try:
            proc.stdout.close()
        except (OSError, ValueError, RuntimeError):
            pass


# ---------------------------------------------------------------- processo filho


def _emit(payload: dict[str, Any]) -> None:
    sys.stdout.write(json.dumps(payload, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def _interrupt_on_break() -> None:
    """No Windows a parada limpa chega como CTRL_BREAK; vira KeyboardInterrupt."""
    sigbreak = getattr(signal, "SIGBREAK", None)
    if sigbreak is None:
        return

    def tratar(_signum, _frame) -> None:
        raise KeyboardInterrupt

    try:
        signal.signal(sigbreak, tratar)
    except (OSError, ValueError):
        pass


async def _capture(udid: str, out: Path) -> None:
    from pymobiledevice3.lockdown import create_using_usbmux
    from pymobiledevice3.services.pcapd import PcapdService

    lockdown = await create_using_usbmux(serial=udid, autopair=False)
    service = PcapdService(lockdown=lockdown)
    await service.connect()
    _emit({"status": "ready"})
    # Sem buffer: cada bloco chega ao disco inteiro e o motor le enquanto grava.
    with open(out, "wb", buffering=0) as fh:
        await service.write_to_pcap(fh, service.watch())


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog=MODULE)
    sub = parser.add_subparsers(dest="command", required=True)
    cap = sub.add_parser("capture")
    cap.add_argument("udid")
    cap.add_argument("--out", required=True)
    args = parser.parse_args(argv)

    if not ios_device_log.is_available():
        _emit({"error": f"pymobiledevice3 nao esta instalado. {ios_device_log.INSTALL_HINT}"})
        return 1
    _interrupt_on_break()
    ios_device_log.use_selector_loop_on_windows()
    try:
        asyncio.run(_capture(args.udid, Path(args.out)))
    except (KeyboardInterrupt, BrokenPipeError):
        return 0
    except Exception as exc:
        _emit({"error": ios_device_log._friendly(exc)})
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
