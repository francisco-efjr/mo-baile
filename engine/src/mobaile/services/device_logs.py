"""
Logs do aparelho (3.34.0): log ao vivo, falhas, arquivo de log e bugreport.
--------------------------------------------------------------------------
Contrato em docs/PROTOCOLO_RPC.md (secao "Logs do aparelho").

- iOS: filho `python -m mobaile.adapters.ios_devlog` (pymobiledevice3, GPL,
  so no filho). Se ele nao conectar, o go-ios do pacote (`ios syslog`).
- Android: `adb logcat -v threadtime`.

O filho entrega linhas a uma thread de leitura; cada registro ganha `seq` e
entra num anel de 100 000 (todos, passem ou nao no filtro). Os que passam no
filtro atual vao para a fila de envio, que uma segunda thread esvazia a cada
~250 ms em lotes de no maximo 500 (`devlog.entries`). O filtro mora no motor:
`devlog.filter` troca sem reiniciar e devolve o que ja estava no anel.
"""

from __future__ import annotations

import json
import logging
import re
import threading
import time
from collections import deque
from collections.abc import Callable
from datetime import datetime
from pathlib import Path
from typing import Any

from mobaile.adapters import android_devlog, devlog_proc, ios_devlog
from mobaile.adapters.ios_wda_launcher import is_physical_udid
from mobaile.domain.errors import (
    AdapterError,
    DeviceNotReadyError,
    InvalidInputError,
    RequestCancelledError,
)
from mobaile.security import logs_dir, validate_device_id

logger = logging.getLogger(__name__)

CAPACITY = 100_000
BATCH_INTERVAL_S = 0.25
BATCH_MAX = 500
FILTER_RESULT_MAX = 2000
START_TIMEOUT_S = 20.0
GO_IOS_TIMEOUT_S = 8.0
ANDROID_READY_S = 0.6
MAX_FILTER_TEXT = 500
MAX_PATHS = 200
PS_REFRESH_S = 5.0

LEVEL_ORDER = {name: i for i, name in enumerate(ios_devlog.LEVELS)}

_FILTER_KEYS = ("min_level", "process", "pid", "text", "regex", "subsystem", "exclude")


class LogFilter:
    """Filtro do contrato. Campo ausente, nulo ou vazio nao filtra."""

    def __init__(self, raw: dict[str, Any] | None = None) -> None:
        raw = raw or {}
        if not isinstance(raw, dict):
            raise InvalidInputError("`filter` precisa ser um objeto.")
        self.raw: dict[str, Any] = {}
        self.min_level: int | None = None
        self.process = self.text = self.subsystem = self.exclude = None
        self.pid: int | None = None
        self.regex: re.Pattern[str] | None = None
        for key in _FILTER_KEYS:
            value = raw.get(key)
            if value is None or value == "":
                continue
            if key == "pid":
                if isinstance(value, bool) or not isinstance(value, (int, float)) or int(value) != value:
                    raise InvalidInputError("`filter.pid` precisa ser um numero inteiro.")
                self.pid = int(value)
                self.raw["pid"] = self.pid
                continue
            if not isinstance(value, str) or len(value) > MAX_FILTER_TEXT:
                raise InvalidInputError(f"`filter.{key}` precisa ser texto de ate {MAX_FILTER_TEXT} caracteres.")
            self.raw[key] = value
            if key == "min_level":
                if value not in LEVEL_ORDER:
                    raise InvalidInputError(f"`filter.min_level` invalido: {value!r}. Use um de "
                                            + ", ".join(ios_devlog.LEVELS) + ".")
                self.min_level = LEVEL_ORDER[value]
            elif key == "regex":
                try:
                    self.regex = re.compile(value)
                except re.error as exc:
                    raise InvalidInputError(f"Expressao regular invalida: {exc}") from exc
            elif key == "subsystem":
                self.subsystem = value
            else:
                setattr(self, key, value.lower())

    def matches(self, e: dict[str, Any]) -> bool:
        if self.min_level is not None and LEVEL_ORDER.get(e["level"], 2) < self.min_level:
            return False
        if self.pid is not None and e["pid"] != self.pid:
            return False
        if self.process is not None and self.process not in (e["process"] or "").lower():
            return False
        if self.subsystem is not None and not (e["subsystem"] or e["tag"] or "").startswith(self.subsystem):
            return False
        message = e["message"]
        if self.text is not None and self.text not in message.lower():
            return False
        if self.regex is not None and not self.regex.search(message):
            return False
        if self.exclude is not None:
            campos = (message, e["process"], e["subsystem"] or "", e["tag"] or "")
            if any(self.exclude in campo.lower() for campo in campos):
                return False
        return True


def _safe_name(texto: str) -> str:
    return re.sub(r"[^A-Za-z0-9._-]", "_", texto or "aparelho")[:80]


def _stamp() -> str:
    return datetime.now().strftime("%Y%m%d-%H%M%S")


def format_line(e: dict[str, Any]) -> str:
    """Uma linha legivel do `.log`. Mensagem de varias linhas vem recuada."""
    ids = "" if e["pid"] is None else f"[{e['pid']}" + ("" if e["tid"] is None else f":{e['tid']}") + "]"
    origem = e["subsystem"] or e["tag"]
    if e["subsystem"] and e["category"]:
        origem = f"{e['subsystem']}:{e['category']}"
    rotulo = f" ({origem})" if origem else ""
    message = e["message"].replace("\r\n", "\n").replace("\n", "\n    ")
    return f"{e['time']} {e['level']:<7} {e['process'] or '-'}{ids}{rotulo}: {message}"


class DeviceLogService:
    """Estado dos Logs do aparelho. Uma captura por vez."""

    def __init__(self, notify: Callable[[str, Any], None], *, adb_path: Callable[[], str],
                 adb_run: Callable[[list[str], int], tuple[int, bytes, bytes]],
                 capacity: int = CAPACITY, batch_interval: float = BATCH_INTERVAL_S,
                 batch_max: int = BATCH_MAX) -> None:
        self.notify = notify
        self._adb_path = adb_path
        self._adb_run = adb_run
        self._batch_interval = batch_interval
        self._batch_max = batch_max
        # Comandos trocaveis nos testes (filhos falsos).
        self.ios_command: Callable[[str], list[str]] = lambda udid: ios_devlog.child_command("stream", udid)
        self.ios_env: Callable[[], dict[str, str] | None] = ios_devlog.child_env
        self.go_ios_command: Callable[[str], list[str] | None] = ios_devlog.go_ios_command
        self.logcat_command: Callable[[str], list[str]] = lambda serial: android_devlog.logcat_command(
            self._adb_path(), serial)
        self.run_ios = ios_devlog.run_child
        self.find_unifiedlog = ios_devlog.find_unifiedlog
        self.start_timeout = START_TIMEOUT_S
        self.go_ios_timeout = GO_IOS_TIMEOUT_S

        self._lock = threading.RLock()
        self._start_lock = threading.Lock()
        self._buffer: deque[dict[str, Any]] = deque(maxlen=capacity)
        self._capacity = capacity
        self._seq = 0
        self._total = 0
        self._matched = 0
        self._dropped = 0
        self._filter = LogFilter()
        self._pending: list[dict[str, Any]] = []
        self._stream: devlog_proc.LineStream | None = None
        self._starting: devlog_proc.LineStream | None = None
        self._running = False
        self.platform: str | None = None
        self.device_id: str | None = None
        self.source: str | None = None
        self.started_at: str | None = None
        self._flusher: threading.Thread | None = None
        self._flusher_stop = threading.Event()
        self._android_crashes: dict[str, dict[str, dict[str, Any]]] = {}
        self._pid_names: dict[int, str] = {}
        self._ps_at = 0.0
        self._ps_busy = False

    # ------------------------------------------------------------- buffer

    def ingest(self, stream: devlog_proc.LineStream | None, entries: list[dict[str, Any]]) -> None:
        with self._lock:
            if stream is not None and stream is not self._stream and stream is not self._starting:
                return
            for entry in entries:
                if self.platform == "android" and not entry["process"] and entry["pid"] is not None:
                    entry["process"] = self._process_name(entry["pid"])
                self._append(entry, notify=True)

    def _append(self, entry: dict[str, Any], notify: bool) -> None:
        self._seq += 1
        entry["seq"] = self._seq
        if len(self._buffer) == self._capacity:
            self._dropped += 1
        self._buffer.append(entry)
        self._total += 1
        if self._filter.matches(entry):
            self._matched += 1
            if notify:
                self._pending.append(entry)

    def _process_name(self, pid: int) -> str:
        nome = self._pid_names.get(pid)
        if nome is None and not self._ps_busy and time.monotonic() - self._ps_at > PS_REFRESH_S:
            self._ps_busy = True
            threading.Thread(target=self._refresh_ps, args=(self.device_id,), daemon=True,
                             name="mobaile-devlog-ps").start()
        return nome or ""

    def _refresh_ps(self, serial: str | None) -> None:
        try:
            if serial:
                rc, out, _ = self._adb_run(["-s", serial, "shell", "ps", "-A", "-o", "PID,NAME"], 10)
                if rc != 0 or not out.strip():
                    rc, out, _ = self._adb_run(["-s", serial, "shell", "ps"], 10)
                nomes = android_devlog.parse_ps(out.decode("utf-8", errors="replace"))
                with self._lock:
                    self._pid_names.update(nomes)
        except Exception as exc:
            logger.debug("ps do aparelho falhou: %s", exc)
        finally:
            with self._lock:
                self._ps_at = time.monotonic()
                self._ps_busy = False

    def flush(self) -> None:
        """Esvazia a fila de envio em lotes de no maximo `batch_max`."""
        with self._lock:
            pending, self._pending = self._pending, []
            counts = {"matched": self._matched, "total": self._total, "dropped": self._dropped}
        for i in range(0, len(pending), self._batch_max):
            self.notify("devlog.entries", {"entries": pending[i:i + self._batch_max], **counts})

    def _flush_loop(self, stop: threading.Event) -> None:
        while not stop.wait(self._batch_interval):
            try:
                self.flush()
            except Exception:
                logger.exception("Falha ao enviar lote de registros do aparelho.")
        self.flush()

    def _ensure_flusher(self) -> None:
        if self._flusher is not None and self._flusher.is_alive():
            return
        self._flusher_stop = threading.Event()
        self._flusher = threading.Thread(target=self._flush_loop, args=(self._flusher_stop,), daemon=True,
                                         name="mobaile-devlog-lotes")
        self._flusher.start()

    def _stop_flusher(self) -> None:
        self._flusher_stop.set()
        flusher, self._flusher = self._flusher, None
        if flusher is not None and flusher is not threading.current_thread():
            flusher.join(timeout=2)

    # ------------------------------------------------------------- captura

    def is_running(self) -> bool:
        return self._running

    def start(self, platform: str, device_id: str | None, filter_raw: Any = None) -> dict[str, Any]:
        if not device_id:
            raise InvalidInputError("Nenhum aparelho selecionado nesta sessao.")
        device_id = validate_device_id(device_id)
        novo_filtro = LogFilter(filter_raw) if filter_raw is not None else None
        with self._start_lock:
            if novo_filtro is not None:
                self._apply_filter(novo_filtro)
            if self._running and self.platform == platform and self.device_id == device_id:
                return self._start_result()
            self.stop()
            if platform == "ios":
                stream, source = self._start_ios(device_id)
            else:
                stream, source = self._start_android(device_id)
            with self._lock:
                self._stream = stream
                self._starting = None
                self._running = True
                self.platform, self.device_id, self.source = platform, device_id, source
                self.started_at = datetime.now().isoformat(timespec="seconds")
            self._ensure_flusher()
            return self._start_result()

    def _start_result(self) -> dict[str, Any]:
        return {"running": self._running, "platform": self.platform, "device_id": self.device_id,
                "source": self.source, "started_at": self.started_at}

    def _new_stream(self, platform: str, device_id: str, cmd: list[str], parse, env=None,
                    name: str = "devlog") -> devlog_proc.LineStream:
        stream = devlog_proc.LineStream(cmd, parse, self.ingest, self._on_exit, env=env, name=name)
        with self._lock:
            self.platform, self.device_id = platform, device_id
            self._starting = stream
        stream.start()
        return stream

    def _start_ios(self, udid: str) -> tuple[devlog_proc.LineStream, str]:
        if not is_physical_udid(udid):
            raise InvalidInputError("Os Logs do aparelho leem um iPhone conectado por cabo; "
                                    "o aparelho selecionado parece um simulador.")
        stream = self._new_stream("ios", udid, self.ios_command(udid), ios_devlog.parse_child_line,
                                  self.ios_env(), "devlog-ios")
        if stream.wait_ready(self.start_timeout):
            return stream, "os_trace"
        erro = stream.failure()
        stream.stop()
        comando = self.go_ios_command(udid)
        if comando:
            logger.info("Log do iPhone pelo pymobiledevice3 falhou (%s); tentando o go-ios.", erro)
            plano_b = self._new_stream("ios", udid, comando, ios_devlog.parse_go_ios_line, None, "devlog-goios")
            if plano_b.wait_ready(self.go_ios_timeout, ready_if_alive=True):
                return plano_b, "go_ios"
            detalhe = plano_b.failure()
            plano_b.stop()
            raise DeviceNotReadyError(erro, detail=f"go-ios: {detalhe}")
        raise DeviceNotReadyError(erro)

    def _start_android(self, serial: str) -> tuple[devlog_proc.LineStream, str]:
        with self._lock:
            self._pid_names = {}
            self._ps_at = 0.0
        stream = self._new_stream("android", serial, self.logcat_command(serial), android_devlog.parse_logcat_line,
                                  None, "devlog-logcat")
        if stream.wait_ready(ANDROID_READY_S, ready_if_alive=True):
            self._refresh_ps(serial)
            return stream, "logcat"
        erro = stream.failure()
        stream.stop()
        raise DeviceNotReadyError("O logcat do aparelho encerrou ao iniciar. Confira o cabo e a depuracao USB.",
                                  detail=erro)

    def _on_exit(self, stream: devlog_proc.LineStream, error: str | None) -> None:
        with self._lock:
            if stream is not self._stream:
                return
            self._stream = None
            self._running = False
            platform = self.platform
        self._stop_flusher()
        if platform == "ios":
            texto = ("O log do iPhone parou. Confira o cabo e se o iPhone esta desbloqueado, "
                     "e inicie de novo.")
        else:
            texto = "O logcat parou. Confira o cabo e a depuracao USB, e inicie de novo."
        if error:
            texto = f"{error} {texto}"
        self.notify("devlog.stopped", {"message": texto})

    def stop(self) -> dict[str, Any]:
        with self._lock:
            stream, self._stream = self._stream, None
            self._running = False
        if stream is not None:
            stream.stop()
        self._stop_flusher()
        return {"running": False, "total": self._total}

    shutdown = stop

    # ------------------------------------------------------------- filtro e estado

    def _apply_filter(self, novo: LogFilter) -> None:
        with self._lock:
            self._filter = novo
            self._matched = sum(1 for e in self._buffer if novo.matches(e))
            self._pending = [e for e in self._pending if novo.matches(e)]

    def _recent_matching(self) -> list[dict[str, Any]]:
        saida: list[dict[str, Any]] = []
        for e in reversed(self._buffer):
            if self._filter.matches(e):
                saida.append(e)
                if len(saida) >= FILTER_RESULT_MAX:
                    break
        saida.reverse()
        return saida

    def set_filter(self, filter_raw: Any) -> dict[str, Any]:
        novo = LogFilter(filter_raw)
        with self._lock:
            self._apply_filter(novo)
            return {"entries": self._recent_matching(), "matched": self._matched, "total": self._total}

    def status(self) -> dict[str, Any]:
        with self._lock:
            return {"running": self._running, "platform": self.platform, "device_id": self.device_id,
                    "source": self.source, "total": self._total, "matched": self._matched,
                    "dropped": self._dropped, "buffer_size": len(self._buffer), "filter": dict(self._filter.raw)}

    def clear(self) -> dict[str, Any]:
        with self._lock:
            self._buffer.clear()
            self._pending = []
            self._total = self._matched = self._dropped = 0
        return {"cleared": True}

    # ------------------------------------------------------------- salvar e carregar

    def save(self, fmt: str = "log", only_filtered: bool = True) -> dict[str, Any]:
        if fmt not in ("log", "jsonl"):
            raise InvalidInputError("`format` precisa ser \"log\" ou \"jsonl\".")
        if not isinstance(only_filtered, bool):
            raise InvalidInputError("`only_filtered` precisa ser verdadeiro ou falso.")
        with self._lock:
            entries = [e for e in self._buffer if not only_filtered or self._filter.matches(e)]
            platform, device = self.platform or "aparelho", self.device_id or "sem-id"
        if not entries:
            raise InvalidInputError("Nenhum registro para salvar.")
        pasta = logs_dir() / "aparelho"
        pasta.mkdir(parents=True, exist_ok=True)
        path = pasta / f"{platform}-{_safe_name(device)}-{_stamp()}.{fmt}"
        with path.open("w", encoding="utf-8", newline="\n") as f:
            for e in entries:
                f.write((json.dumps(e, ensure_ascii=False) if fmt == "jsonl" else format_line(e)) + "\n")
        return {"path": str(path), "count": len(entries), "bytes": path.stat().st_size}

    def load(self, path_raw: Any) -> dict[str, Any]:
        """Carrega um `.jsonl` (convertido do `.logarchive` ou salvo) no anel."""
        if not isinstance(path_raw, str) or not path_raw.strip():
            raise InvalidInputError("`path` precisa ser o caminho de um arquivo .jsonl.")
        path = Path(path_raw).expanduser()
        if path.suffix.lower() not in (".jsonl", ".json", ".ndjson") or not path.is_file():
            raise InvalidInputError(f"Arquivo .jsonl nao encontrado: {path}")
        self.stop()
        with self._lock:
            self._buffer.clear()
            self._pending = []
            self._total = self._matched = self._dropped = 0
            ignoradas = 0
            with path.open("r", encoding="utf-8", errors="replace") as f:
                for linha in f:
                    linha = linha.strip()
                    if not linha:
                        continue
                    try:
                        entry = ios_devlog.entry_from_record(json.loads(linha))
                    except (json.JSONDecodeError, RecursionError):
                        entry = None
                    if entry is None:
                        ignoradas += 1
                        continue
                    self._append(entry, notify=False)
            if self._total == 0:
                raise InvalidInputError("O arquivo nao tem registros de log reconhecidos.",
                                        detail=f"{ignoradas} linhas ignoradas")
            self.source = "archive"
            self.started_at = datetime.now().isoformat(timespec="seconds")
            return {"total": self._total, "source": "archive", "matched": self._matched,
                    "entries": self._recent_matching()}

    # ------------------------------------------------------------- falhas

    def crash_list(self, platform: str, device_id: str) -> dict[str, Any]:
        device_id = validate_device_id(device_id)
        if platform == "ios":
            payload = self.run_ios(["crash-list", device_id], timeout=40)
            reports = []
            for r in payload.get("reports", []):
                if isinstance(r, dict) and isinstance(r.get("path"), str):
                    reports.append({"path": r["path"], "name": r.get("name") or r["path"].rsplit("/", 1)[-1],
                                    "process": crash_process(r.get("name") or r["path"]),
                                    "size": int(r.get("size") or 0), "modified": r.get("modified")})
        else:
            reports = []
            rc, out, _err = self._adb_run(["-s", device_id, "shell", "ls", "-l", android_devlog.TOMBSTONES_DIR], 15)
            texto = out.decode("utf-8", errors="replace")
            if rc == 0 and "denied" not in texto.lower():
                reports.extend(android_devlog.parse_tombstones(texto))
            rc, out, err = self._adb_run(["-s", device_id, "logcat", "-b", "crash", "-d", "-v", "threadtime"], 20)
            if rc != 0 and not out:
                raise AdapterError("Nao foi possivel ler o buffer de falhas do logcat.",
                                   detail=err.decode("utf-8", errors="replace")[-500:])
            grupos = android_devlog.group_crash_buffer(out.decode("utf-8", errors="replace"))
            with self._lock:
                self._android_crashes[device_id] = {g["path"]: g for g in grupos}
            reports.extend({k: v for k, v in g.items() if k != "text"} for g in grupos)
        reports.sort(key=lambda r: r.get("modified") or "", reverse=True)
        return {"reports": reports}

    def _validate_paths(self, platform: str, paths: Any) -> list[str]:
        if not isinstance(paths, list) or not paths or len(paths) > MAX_PATHS:
            raise InvalidInputError(f"`paths` precisa ser uma lista de 1 a {MAX_PATHS} caminhos.")
        return [self._validate_path(platform, p) for p in paths]

    @staticmethod
    def _validate_path(platform: str, path: Any) -> str:
        if not isinstance(path, str) or not path or len(path) > 1024 or "\x00" in path:
            raise InvalidInputError("Caminho de relatorio invalido.")
        if platform == "ios":
            if not path.startswith("/") or ".." in path.split("/"):
                raise InvalidInputError(f"Caminho de relatorio invalido: {path!r}")
        elif not (re.fullmatch(re.escape(android_devlog.CRASH_PREFIX) + r"\d+", path)
                  or re.fullmatch(re.escape(android_devlog.TOMBSTONES_DIR) + r"/[A-Za-z0-9_.-]+", path)):
            raise InvalidInputError(f"Caminho de relatorio invalido: {path!r}")
        return path

    def _android_crash(self, serial: str, path: str) -> dict[str, Any]:
        with self._lock:
            achado = self._android_crashes.get(serial, {}).get(path)
        if achado is None:
            raise InvalidInputError("Esta falha nao esta mais na lista. Atualize a lista de falhas.")
        return achado

    def crash_pull(self, platform: str, device_id: str, paths_raw: Any) -> dict[str, Any]:
        device_id = validate_device_id(device_id)
        paths = self._validate_paths(platform, paths_raw)
        pasta = logs_dir() / "falhas" / f"{_safe_name(device_id)}-{_stamp()}"
        pasta.mkdir(parents=True, exist_ok=True)
        files: list[str] = []
        if platform == "ios":
            payload = self.run_ios(["crash-pull", device_id, str(pasta), *paths], timeout=280)
            files = [str(f) for f in payload.get("files", [])]
        else:
            for path in paths:
                if path.startswith(android_devlog.CRASH_PREFIX):
                    falha = self._android_crash(device_id, path)
                    destino = pasta / falha["name"]
                    destino.write_text(falha["text"], encoding="utf-8")
                    files.append(str(destino))
                    continue
                rc, _out, err = self._adb_run(["-s", device_id, "pull", path, str(pasta)], 60)
                destino = pasta / path.rsplit("/", 1)[-1]
                if rc != 0 or not destino.exists():
                    raise AdapterError("Nao foi possivel copiar o tombstone (o Android costuma exigir root).",
                                       detail=err.decode("utf-8", errors="replace")[-500:])
                files.append(str(destino))
        return {"folder": str(pasta), "files": files}

    def crash_read(self, platform: str, device_id: str, path_raw: Any) -> dict[str, Any]:
        device_id = validate_device_id(device_id)
        path = self._validate_path(platform, path_raw)
        if platform == "ios":
            payload = self.run_ios(["crash-read", device_id, path, "--max", str(ios_devlog.MAX_READ_BYTES)],
                                   timeout=40)
            name, text = str(payload.get("name") or path.rsplit("/", 1)[-1]), str(payload.get("text") or "")
            truncated = bool(payload.get("truncated"))
            if len(text.encode("utf-8")) > ios_devlog.MAX_READ_BYTES:
                text, truncated = ios_devlog.truncate_bytes(text.encode("utf-8"))[0], True
        elif path.startswith(android_devlog.CRASH_PREFIX):
            falha = self._android_crash(device_id, path)
            name = falha["name"]
            text, truncated = ios_devlog.truncate_bytes(falha["text"].encode("utf-8"))
        else:
            rc, out, err = self._adb_run(["-s", device_id, "exec-out", "cat", path], 30)
            if rc != 0:
                raise AdapterError("Nao foi possivel ler o tombstone (o Android costuma exigir root).",
                                   detail=err.decode("utf-8", errors="replace")[-500:])
            name = path.rsplit("/", 1)[-1]
            text, truncated = ios_devlog.truncate_bytes(out)
        return {"name": name, "text": text, "truncated": truncated,
                "format": "ips" if name.lower().endswith(".ips") else "text"}

    # ------------------------------------------------------------- coletas longas

    def logarchive_collect(self, platform: str, device_id: str, minutes_raw: Any = None, *,
                           progress: Callable[[str, float | None], None] = lambda *_: None,
                           check_cancelled: Callable[[], None] | None = None) -> dict[str, Any]:
        if platform != "ios":
            raise InvalidInputError("O arquivo de log (.logarchive) so existe no iPhone. "
                                    "No Android, use o bugreport.")
        device_id = validate_device_id(device_id)
        minutes = 30 if minutes_raw is None else minutes_raw
        if isinstance(minutes, bool) or not isinstance(minutes, (int, float)) or int(minutes) != minutes \
                or not 1 <= minutes <= 1440:
            raise InvalidInputError("`minutes` precisa ser um inteiro de 1 a 1440.")
        minutes = int(minutes)
        pasta = logs_dir() / "aparelho"
        pasta.mkdir(parents=True, exist_ok=True)
        base = f"ios-{_safe_name(device_id)}-{_stamp()}"
        out = pasta / f"{base}.logarchive"
        out.mkdir(parents=True, exist_ok=True)
        progress(f"Pedindo ao iPhone o log dos ultimos {minutes} minutos", None)

        def andamento(obj: dict[str, Any]) -> None:
            progress(f"Recebendo o arquivo de log do iPhone ({obj.get('elapsed', 0)} s)", None)

        try:
            payload = self.run_ios(["archive", device_id, str(out), "--minutes", str(minutes)], timeout=600,
                                   on_line=andamento, check_cancelled=check_cancelled)
        except (RequestCancelledError, AdapterError):
            _remove_tree(out)
            raise
        size = int(payload.get("bytes") or ios_devlog.dir_size(out))
        result: dict[str, Any] = {"path": str(out), "bytes": size, "converted": False, "jsonl_path": None,
                                  "count": None}
        exe = self.find_unifiedlog()
        if exe:
            progress("Convertendo o arquivo de log para leitura no Mo baile", 80)
            jsonl = pasta / f"{base}.jsonl"
            try:
                rc, tail = devlog_proc.run_lines(ios_devlog.unifiedlog_command(exe, out, jsonl), lambda _l: None,
                                                 timeout=280, check_cancelled=check_cancelled)
                if rc == 0 and jsonl.is_file():
                    with jsonl.open("rb") as f:
                        count = sum(1 for linha in f if linha.strip())
                    result.update(converted=True, jsonl_path=str(jsonl), count=count)
                else:
                    result["warning"] = "A conversao do arquivo de log falhou: " + ("; ".join(tail[-2:]) or f"codigo {rc}")
            except AdapterError as exc:
                result["warning"] = f"A conversao do arquivo de log falhou: {exc}"
        progress("Arquivo de log pronto", 100)
        return result

    def bugreport_collect(self, platform: str, device_id: str, *,
                          progress: Callable[[str, float | None], None] = lambda *_: None,
                          check_cancelled: Callable[[], None] | None = None) -> dict[str, Any]:
        if platform != "android":
            raise InvalidInputError("O bugreport e do Android. No iPhone, use o arquivo de log.")
        device_id = validate_device_id(device_id)
        pasta = logs_dir() / "aparelho"
        pasta.mkdir(parents=True, exist_ok=True)
        destino = pasta / f"android-{_safe_name(device_id)}-{_stamp()}-bugreport.zip"
        progress("Gerando o bugreport no aparelho (leva alguns minutos)", 0)

        def linha(texto: str) -> None:
            pct = android_devlog.bugreport_percent(texto)
            if pct is not None:
                progress("Gerando o bugreport no aparelho", pct)

        rc, tail = devlog_proc.run_lines([self._adb_path(), "-s", device_id, "bugreport", str(destino)], linha,
                                         timeout=880, check_cancelled=check_cancelled)
        if rc != 0 or not destino.is_file():
            raise AdapterError("O bugreport nao foi gerado. Confira o cabo e a depuracao USB.",
                               detail="\n".join(tail[-5:]))
        progress("Bugreport pronto", 100)
        return {"path": str(destino), "bytes": destino.stat().st_size}


def crash_process(name: str) -> str:
    """`MeuApp-2026-12-09-101112.ips` -> `MeuApp`."""
    base = name.rsplit("/", 1)[-1]
    m = re.match(r"^(.+?)[-_.]\d{4}-\d\d-\d\d", base)
    if m:
        return m.group(1)
    return base.rsplit(".", 1)[0] or base


def _remove_tree(path: Path) -> None:
    import shutil

    try:
        shutil.rmtree(path, ignore_errors=True)
    except OSError:
        pass

