"""
Logs do iPhone fisico (3.34.0): log ao vivo, falhas e arquivo de log.
--------------------------------------------------------------------
Tudo que fala com o aparelho roda como processo filho
(`python -m mobaile.adapters.ios_devlog ...`). O pymobiledevice3 e GPL e
nunca e importado no processo do motor, so aqui dentro do filho, igual ao
`ios_device_log`. Os servicos usados sao do lockdown e funcionam pelo cabo sem
o tunel de desenvolvedor do iOS 17:

- `os_trace_relay` (`OsTraceService`): `syslog()` ao vivo e `collect()`, que
  extrai o `/var/db/diagnostics` num `.logarchive`;
- `crashreportcopymobile` (`CrashReportsManager` + o `.afc` dele): lista, le e
  copia os relatorios de falha.

Protocolo do filho: uma linha JSON por mensagem no stdout.

- `stream <udid>`: `{"status": "ready"}` ou `{"error", "kind"}`, depois um
  registro ja no formato do contrato (sem `seq`) por linha.
- `crash-list <udid>`: `{"reports": [{path, name, size, modified}]}`.
- `crash-pull <udid> <pasta> <caminho>...`: `{"files": [...]}`.
- `crash-read <udid> <caminho> [--max N]`: `{"name", "text", "truncated"}`.
- `archive <udid> <pasta> --minutes N`: `{"status": "collecting", "elapsed"}`
  de tempos em tempos, depois `{"path", "bytes"}`.

Do lado do motor ficam os tradutores (nivel, linha do filho, linha do go-ios,
registro do conversor `unifiedlog_iterator`) e os localizadores do go-ios e do
conversor.
"""

from __future__ import annotations

import argparse
import asyncio
import json
import os
import re
import sys
import time
from datetime import datetime
from pathlib import Path
from typing import Any

from mobaile import compat
from mobaile.adapters import ios_device_log
from mobaile.domain.errors import AdapterError

MODULE = "mobaile.adapters.ios_devlog"
MAX_READ_BYTES = 512 * 1024
MAX_CRASH_LIST = 2000

# SyslogLogLevel do pymobiledevice3 -> nivel do contrato.
IOS_LEVELS = {0x00: "notice", 0x01: "info", 0x02: "debug", 0x03: "notice", 0x10: "error", 0x11: "fault"}
LEVELS = ("debug", "info", "notice", "warning", "error", "fault")


def ios_level(value: Any) -> str:
    try:
        return IOS_LEVELS.get(int(value), "notice")
    except (TypeError, ValueError):
        return "notice"


def format_time(dt: datetime) -> str:
    """`YYYY-MM-DD HH:MM:SS.mmm`, sempre no horario local e sem fuso."""
    if dt.tzinfo is not None:
        dt = dt.astimezone().replace(tzinfo=None)
    return dt.strftime("%Y-%m-%d %H:%M:%S.") + f"{dt.microsecond // 1000:03d}"


def _basename(path: Any) -> str:
    texto = str(path or "")
    return texto.replace("\\", "/").rsplit("/", 1)[-1]


def _int_or_none(value: Any) -> int | None:
    if isinstance(value, bool):
        return None
    try:
        return int(value)
    except (TypeError, ValueError):
        return None


def _str_or_none(value: Any) -> str | None:
    if value is None:
        return None
    texto = str(value)
    return texto or None


def make_entry(*, time_s: str, pid: Any = None, tid: Any = None, process: Any = "", level: str = "notice",
               subsystem: Any = None, category: Any = None, tag: Any = None, message: Any = "") -> dict[str, Any]:
    return {
        "time": time_s,
        "pid": _int_or_none(pid),
        "tid": _int_or_none(tid),
        "process": str(process or ""),
        "level": level if level in LEVELS else "notice",
        "subsystem": _str_or_none(subsystem),
        "category": _str_or_none(category),
        "tag": _str_or_none(tag),
        "message": str(message if message is not None else ""),
    }


# ---------------------------------------------------------------- linha do filho


def parse_child_line(line: str):
    """Linha do filho `stream` -> ("ready"|"error"|"entry", dado) ou None."""
    line = line.strip()
    if not line.startswith("{"):
        return None
    try:
        obj = json.loads(line)
    except json.JSONDecodeError:
        return None
    if not isinstance(obj, dict):
        return None
    if "error" in obj:
        return ("error", str(obj["error"]))
    if obj.get("status") == "ready":
        return ("ready", None)
    if "message" not in obj or "time" not in obj:
        return None
    return ("entry", make_entry(
        time_s=str(obj.get("time")), pid=obj.get("pid"), tid=obj.get("tid"), process=obj.get("process"),
        level=str(obj.get("level") or "notice"), subsystem=obj.get("subsystem"),
        category=obj.get("category"), message=obj.get("message"),
    ))


# ---------------------------------------------------------------- go-ios (plano B)

_MESES = {m: i for i, m in enumerate(("Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct",
                                       "Nov", "Dec"), start=1)}
# "Dec  9 10:11:12 iPhone SpringBoard(FrontBoard)[58] <Notice>: mensagem"
_SYSLOG = re.compile(
    r"^(?P<mon>[A-Z][a-z]{2})\s+(?P<day>\d{1,2})\s+(?P<time>\d\d:\d\d:\d\d)(?:\.(?P<frac>\d+))?\s+(?P<host>\S+)\s+"
    r"(?P<proc>[^\[\(]+?)(?:\((?P<lib>[^)]*)\))?\[(?P<pid>\d+)\](?:\s+<(?P<level>[A-Za-z ]+)>)?:\s?(?P<msg>.*)$",
    re.DOTALL,
)
_GO_IOS_LEVELS = {"notice": "notice", "default": "notice", "info": "info", "debug": "debug",
                  "warning": "warning", "warn": "warning", "error": "error", "err": "error",
                  "fault": "fault", "critical": "fault", "crit": "fault", "alert": "fault", "emergency": "fault"}


def _syslog_time(mon: str, day: str, hms: str, frac: str | None, now: datetime | None = None) -> str:
    now = now or datetime.now()
    mes = _MESES.get(mon, now.month)
    ano = now.year - 1 if mes > now.month else now.year
    ms = (frac or "000")[:3].ljust(3, "0")
    return f"{ano:04d}-{mes:02d}-{int(day):02d} {hms}.{ms}"


def parse_syslog_text(texto: str, now: datetime | None = None) -> dict[str, Any] | None:
    m = _SYSLOG.match(texto.strip("\r\n"))
    if not m:
        return None
    nivel = _GO_IOS_LEVELS.get((m["level"] or "notice").strip().lower(), "notice")
    return make_entry(
        time_s=_syslog_time(m["mon"], m["day"], m["time"], m["frac"], now),
        pid=m["pid"], process=m["proc"].strip(), level=nivel, subsystem=m["lib"] or None, message=m["msg"],
    )


def parse_go_ios_line(line: str, now: datetime | None = None):
    """Linha do `ios syslog` -> ("entry", registro) ou None. Defensivo.

    O go-ios escreve um JSON por linha: `{"msg": "<linha do syslog>"}` ou, com
    `--parse`, campos ja separados. Linha que nao e JSON ainda pode ser o
    syslog cru (`--nojson`). O que faltar fica nulo.
    """
    line = line.strip()
    if not line:
        return None
    obj: Any = None
    if line.startswith("{"):
        try:
            obj = json.loads(line)
        except json.JSONDecodeError:
            obj = None
    if not isinstance(obj, dict):
        entry = parse_syslog_text(line, now)
        return ("entry", entry) if entry else None
    if "message" in obj or "process" in obj:
        nivel = _GO_IOS_LEVELS.get(str(obj.get("level") or "notice").strip("<> ").lower(), "notice")
        tempo = obj.get("timestamp") or obj.get("time")
        return ("entry", make_entry(
            time_s=_coerce_time(tempo) or format_time(now or datetime.now()), pid=obj.get("pid"),
            process=_basename(obj.get("process")), level=nivel, subsystem=obj.get("subsystem") or obj.get("library"),
            category=obj.get("category"), message=obj.get("message", ""),
        ))
    texto = obj.get("msg")
    if not isinstance(texto, str):
        return None
    if "level" in obj and "time" in obj and len(obj) <= 4 and not _SYSLOG.match(texto):
        return None  # log proprio do go-ios (logrus), nao do aparelho
    entry = parse_syslog_text(texto, now)
    if entry is None:
        entry = make_entry(time_s=format_time(now or datetime.now()), message=texto)
    return ("entry", entry)


# ---------------------------------------------------------------- conversor e arquivos jsonl

_UNIFIED_LEVELS = {"default": "notice", "info": "info", "debug": "debug", "error": "error", "fault": "fault",
                   "useraction": "notice", "notice": "notice", "warning": "warning"}


def _coerce_time(value: Any) -> str | None:
    """RFC 3339 (com nanossegundos e `Z`) ou numero em ns/s desde a epoca."""
    if value is None or isinstance(value, bool):
        return None
    if isinstance(value, (int, float)):
        segundos = float(value)
        if segundos > 1e14:  # nanossegundos
            segundos /= 1e9
        elif segundos > 1e11:  # milissegundos
            segundos /= 1e3
        try:
            return format_time(datetime.fromtimestamp(segundos))
        except (OverflowError, OSError, ValueError):
            return None
    texto = str(value).strip()
    m = re.match(r"^(\d{4}-\d\d-\d\d)[T ](\d\d:\d\d:\d\d)(?:\.(\d+))?\s*(Z|[+-]\d\d:?\d\d)?$", texto)
    if not m:
        return None
    frac = (m[3] or "0")[:6].ljust(6, "0")
    fuso = m[4]
    if fuso == "Z":
        fuso = "+00:00"
    elif fuso and ":" not in fuso:
        fuso = fuso[:3] + ":" + fuso[3:]
    try:
        dt = datetime.fromisoformat(f"{m[1]}T{m[2]}.{frac}{fuso or ''}")
    except ValueError:
        return None
    return format_time(dt)


def entry_from_record(obj: Any) -> dict[str, Any] | None:
    """Um objeto JSON de arquivo -> registro do contrato, ou None.

    Aceita o `.jsonl` do `devlog.save` (ja no formato) e o `LogData` do
    `unifiedlog_iterator` (`timestamp`/`time`, `pid`, `thread_id`, `process`,
    `log_type`, `subsystem`, `category`, `message`). Campo desconhecido e
    ignorado.
    """
    if not isinstance(obj, dict) or "message" not in obj:
        return None
    if obj.get("level") in LEVELS and isinstance(obj.get("time"), str):
        tempo = obj["time"]
        nivel = obj["level"]
    else:
        tempo = _coerce_time(obj.get("timestamp", obj.get("time")))
        if tempo is None:
            return None
        bruto = str(obj.get("log_type") or obj.get("level") or "default").replace(" ", "").lower()
        nivel = _UNIFIED_LEVELS.get(bruto, "notice")
    return make_entry(
        time_s=tempo, pid=obj.get("pid"), tid=obj.get("tid", obj.get("thread_id")),
        process=_basename(obj.get("process")), level=nivel, subsystem=obj.get("subsystem"),
        category=obj.get("category"), tag=obj.get("tag"), message=obj.get("message"),
    )


def _app_tools_dir() -> Path:
    """`<app>/tools/ios`: o motor do pacote mora em `<app>/engine/src/mobaile`."""
    return Path(__file__).resolve().parents[4] / "tools" / "ios"


def _tools_dirs() -> list[Path]:
    pastas = []
    if os.environ.get("MOBAILE_TOOLS_DIR"):
        pastas.append(Path(os.environ["MOBAILE_TOOLS_DIR"]))
    pastas.append(_app_tools_dir())
    return pastas


def find_go_ios() -> str | None:
    from mobaile.adapters.ios_wda_launcher import find_go_ios as achar

    achado = achar()
    if achado:
        return achado
    for pasta in _tools_dirs():
        candidato = pasta / "go-ios" / compat.executable_name("ios")
        if compat.is_executable(candidato):
            return str(candidato)
    return None


def find_unifiedlog() -> str | None:
    """`unifiedlog_iterator` (Mandiant, Apache-2.0): pacote, variavel ou PATH."""
    exe = compat.executable_name("unifiedlog_iterator")
    for pasta in _tools_dirs():
        base = pasta / "unifiedlog"
        if base.is_dir():
            for candidato in sorted(base.glob(f"**/{exe}")):
                if compat.is_executable(candidato):
                    return str(candidato)
    direto = os.environ.get("MOBAILE_UNIFIEDLOG_PATH")
    if direto and compat.is_executable(direto):
        return direto
    return compat.find_tool("unifiedlog_iterator")


def go_ios_command(udid: str) -> list[str] | None:
    exe = find_go_ios()
    return [exe, "syslog", f"--udid={udid}"] if exe else None


def unifiedlog_command(exe: str, archive: Path, out: Path) -> list[str]:
    return [exe, "--mode", "log-archive", "--input", str(archive), "--output", str(out), "--format", "jsonl"]


def child_command(*args: str) -> list[str]:
    return [sys.executable, "-m", MODULE, *args]


def child_env() -> dict[str, str]:
    return ios_device_log._child_env()


def run_child(args: list[str], *, timeout: float, on_line=None, check_cancelled=None) -> dict[str, Any]:
    """Roda o filho numa tacada e devolve o ultimo JSON que ele escreveu.

    `on_line` recebe cada JSON intermediario (progresso). `{"error"}` vira
    `AdapterError` com o texto amigavel do filho.
    """
    from mobaile.adapters import devlog_proc

    ultimo: dict[str, Any] = {}

    def linha(texto: str) -> None:
        nonlocal ultimo
        texto = texto.strip()
        if not texto.startswith("{"):
            return
        try:
            obj = json.loads(texto)
        except json.JSONDecodeError:
            return
        if not isinstance(obj, dict):
            return
        if "status" in obj and on_line is not None:
            on_line(obj)
            return
        ultimo = obj

    rc, tail = devlog_proc.run_lines(child_command(*args), linha, timeout=timeout,
                                     check_cancelled=check_cancelled, env=child_env())
    if "error" in ultimo:
        raise AdapterError(str(ultimo["error"]))
    if not ultimo:
        raise AdapterError("O iPhone nao respondeu.", detail="\n".join(tail[-5:]) or f"codigo {rc}")
    return ultimo


# ---------------------------------------------------------------- processo filho


def _emit(payload: dict[str, Any]) -> None:
    sys.stdout.write(json.dumps(payload, ensure_ascii=False) + "\n")
    sys.stdout.flush()


async def _lockdown(udid: str):
    from pymobiledevice3.lockdown import create_using_usbmux

    return await create_using_usbmux(serial=udid, autopair=False)


async def _stream(udid: str) -> None:
    from pymobiledevice3.services.os_trace import OsTraceService

    lockdown = await _lockdown(udid)
    service = OsTraceService(lockdown=lockdown)
    out = sys.stdout

    async def descarga() -> None:
        # O aparelho manda milhares de registros por segundo: flush por linha
        # custaria uma chamada de sistema cada. Descarrega a cada 100 ms.
        while True:
            await asyncio.sleep(0.1)
            out.flush()

    tarefa = asyncio.create_task(descarga())
    ready = False
    try:
        async for entry in service.syslog():
            if not ready:
                _emit({"status": "ready"})
                ready = True
            label = entry.label
            out.write(json.dumps({
                "time": format_time(entry.timestamp),
                "pid": entry.pid,
                "tid": entry.thread_id,
                "process": _basename(entry.filename),
                "level": ios_level(entry.level),
                "subsystem": label.subsystem if label else None,
                "category": label.category if label else None,
                "message": entry.message,
            }, ensure_ascii=False) + "\n")
    finally:
        tarefa.cancel()
        out.flush()


async def _crash_list(udid: str) -> None:
    from pymobiledevice3.services.crash_reports import CrashReportsManager

    lockdown = await _lockdown(udid)
    reports: list[dict[str, Any]] = []
    async with CrashReportsManager(lockdown) as manager:
        for path in await manager.ls("/", depth=-1):
            if len(reports) >= MAX_CRASH_LIST:
                break
            try:
                info = await manager.afc.stat(path)
            except Exception:
                continue
            if info.get("st_ifmt") != "S_IFREG":
                continue
            mtime = info.get("st_mtime")
            reports.append({
                "path": path,
                "name": _basename(path),
                "size": int(info.get("st_size") or 0),
                "modified": mtime.strftime("%Y-%m-%d %H:%M:%S") if isinstance(mtime, datetime) else None,
            })
    _emit({"reports": reports})


async def _crash_pull(udid: str, out: str, paths: list[str]) -> None:
    from pymobiledevice3.services.crash_reports import CrashReportsManager

    lockdown = await _lockdown(udid)
    files: list[str] = []
    async with CrashReportsManager(lockdown) as manager:
        for path in paths:
            await manager.pull(out, path, erase=False, progress_bar=False)
            destino = Path(out) / _basename(path)
            if destino.exists():
                files.append(str(destino))
    _emit({"files": files})


async def _crash_read(udid: str, path: str, limit: int) -> None:
    from pymobiledevice3.services.crash_reports import CrashReportsManager

    lockdown = await _lockdown(udid)
    async with CrashReportsManager(lockdown) as manager:
        data = await manager.afc.get_file_contents(path)
    text, truncated = truncate_bytes(data, limit)
    _emit({"name": _basename(path), "text": text, "truncated": truncated})


def truncate_bytes(data: bytes, limit: int = MAX_READ_BYTES) -> tuple[str, bool]:
    """Ate `limit` bytes em texto; o caractere cortado no meio some."""
    truncated = len(data) > limit
    return data[:limit].decode("utf-8", errors="ignore" if truncated else "replace"), truncated


def dir_size(path: Path) -> int:
    total = 0
    for item in path.rglob("*"):
        try:
            if item.is_file():
                total += item.stat().st_size
        except OSError:
            pass
    return total


async def _archive(udid: str, out: str, minutes: int) -> None:
    from pymobiledevice3.services.os_trace import OsTraceService

    lockdown = await _lockdown(udid)
    service = OsTraceService(lockdown=lockdown)
    inicio = time.monotonic()

    async def batimento() -> None:
        while True:
            await asyncio.sleep(2)
            _emit({"status": "collecting", "elapsed": round(time.monotonic() - inicio)})

    tarefa = asyncio.create_task(batimento())
    try:
        await service.collect(out, start_time=int(time.time()) - minutes * 60)
    finally:
        tarefa.cancel()
    _emit({"path": out, "bytes": dir_size(Path(out))})


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog=MODULE, description="Logs do iPhone por cabo (pymobiledevice3).")
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("stream").add_argument("udid")
    sub.add_parser("crash-list").add_argument("udid")
    pull = sub.add_parser("crash-pull")
    pull.add_argument("udid")
    pull.add_argument("out")
    pull.add_argument("paths", nargs="+")
    read = sub.add_parser("crash-read")
    read.add_argument("udid")
    read.add_argument("path")
    read.add_argument("--max", type=int, default=MAX_READ_BYTES)
    archive = sub.add_parser("archive")
    archive.add_argument("udid")
    archive.add_argument("out")
    archive.add_argument("--minutes", type=int, default=30)
    args = parser.parse_args(argv)

    if not ios_device_log.is_available():
        _emit({"error": f"pymobiledevice3 nao esta instalado. {ios_device_log.install_hint()}",
               "kind": "ToolNotFound"})
        return 1
    ios_device_log.use_selector_loop_on_windows()
    if args.command == "stream":
        coro = _stream(args.udid)
    elif args.command == "crash-list":
        coro = _crash_list(args.udid)
    elif args.command == "crash-pull":
        coro = _crash_pull(args.udid, args.out, args.paths)
    elif args.command == "crash-read":
        coro = _crash_read(args.udid, args.path, args.max)
    else:
        coro = _archive(args.udid, args.out, args.minutes)
    try:
        asyncio.run(coro)
    except (KeyboardInterrupt, BrokenPipeError):
        return 0
    except Exception as exc:
        _emit({"error": ios_device_log._friendly(exc), "kind": type(exc).__name__})
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
