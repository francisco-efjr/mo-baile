"""
Logs do aparelho Android (3.34.0): logcat, buffer de falhas, tombstones e bugreport.
----------------------------------------------------------------------------------
Tudo pelo adb do motor. Aqui ficam so os tradutores puros (linha do
`logcat -v threadtime`, `ls -l` dos tombstones, progresso do bugreport) e as
linhas de comando; quem roda processo e o servico `device_logs`.
"""

from __future__ import annotations

import re
from datetime import datetime
from typing import Any

from mobaile.adapters.ios_devlog import make_entry

ANDROID_LEVELS = {"V": "debug", "D": "debug", "I": "info", "W": "warning", "E": "error", "F": "fault", "A": "fault"}
TOMBSTONES_DIR = "/data/tombstones"
CRASH_PREFIX = "logcat-crash:"
# Ao ligar, traz as ultimas linhas que ja estavam no buffer: contexto do que
# acabou de acontecer, sem a rajada do buffer inteiro.
RECENT_LINES = 1000

# "12-09 10:11:12.345  1234  5678 I ActivityManager: Start proc ..."
_THREADTIME = re.compile(
    r"^(?:(?P<year>\d{4})-)?(?P<mon>\d\d)-(?P<day>\d\d)\s+(?P<time>\d\d:\d\d:\d\d\.\d{3})\d*\s+"
    r"(?:(?P<uid>\S+)\s+)??(?P<pid>\d+)\s+(?P<tid>\d+)\s+(?P<level>[VDIWEFA])\s+(?P<tag>.*?)\s*: ?(?P<msg>.*)$"
)
_LS_LINE = re.compile(
    r"^(?P<perm>-[rwxsStT-]{9})\S*\s+\d+\s+\S+\s+\S+\s+(?P<size>\d+)\s+"
    r"(?P<date>\d{4}-\d\d-\d\d)\s+(?P<time>\d\d:\d\d)(?::\d\d)?\s+(?P<name>\S.*)$"
)
_PROGRESS = re.compile(r"\[\s*(\d{1,3})%\]")
_JAVA_PROCESS = re.compile(r"Process: ([\w.:]+)")
_NATIVE_PROCESS = re.compile(r">>> ([\w.:/]+) <<<")


def logcat_command(adb: str, serial: str) -> list[str]:
    return [adb, "-s", serial, "logcat", "-v", "threadtime", "-T", str(RECENT_LINES)]


def parse_threadtime(line: str, now: datetime | None = None) -> dict[str, Any] | None:
    """Uma linha do `logcat -v threadtime` -> registro (sem `seq`), ou None."""
    m = _THREADTIME.match(line.rstrip("\r\n"))
    if not m:
        return None
    now = now or datetime.now()
    mes = int(m["mon"])
    ano = int(m["year"]) if m["year"] else (now.year - 1 if mes > now.month else now.year)
    return make_entry(
        time_s=f"{ano:04d}-{mes:02d}-{m['day']} {m['time']}",
        pid=m["pid"], tid=m["tid"], process="", level=ANDROID_LEVELS[m["level"]],
        tag=m["tag"].strip() or None, message=m["msg"],
    )


def parse_logcat_line(line: str):
    """Para o `LineStream`: toda linha valida e registro; o resto e ignorado."""
    entry = parse_threadtime(line)
    return ("entry", entry) if entry else None


def parse_ps(texto: str) -> dict[int, str]:
    """Saida do `ps -A -o PID,NAME` (ou do `ps` antigo) -> pid: nome."""
    nomes: dict[int, str] = {}
    for linha in texto.splitlines()[1:]:
        partes = linha.split()
        if len(partes) < 2:
            continue
        if partes[0].isdigit():
            nomes[int(partes[0])] = partes[-1]
        elif len(partes) >= 9 and partes[1].isdigit():  # ps antigo: USER PID ... NAME
            nomes[int(partes[1])] = partes[-1]
    return nomes


def parse_tombstones(texto: str) -> list[dict[str, Any]]:
    """`ls -l /data/tombstones` -> relatorios. O `.pb` (protobuf) fica de fora."""
    reports = []
    for linha in texto.splitlines():
        m = _LS_LINE.match(linha.strip())
        if not m or m["name"].endswith(".pb"):
            continue
        reports.append({
            "path": f"{TOMBSTONES_DIR}/{m['name']}",
            "name": m["name"],
            "process": "tombstone",
            "size": int(m["size"]),
            "modified": f"{m['date']} {m['time']}:00" if m["time"].count(":") == 1 else f"{m['date']} {m['time']}",
        })
    return reports


def group_crash_buffer(texto: str) -> list[dict[str, Any]]:
    """`logcat -b crash -d` -> uma falha por sequencia de linhas do mesmo pid.

    Devolve relatorios com o texto junto (`text`), que o servico guarda para
    `crash.read` e `crash.pull`: o buffer de falhas nao e arquivo no aparelho.
    """
    grupos: list[tuple[dict[str, Any], list[str]]] = []
    for linha in texto.splitlines():
        entry = parse_threadtime(linha)
        if entry is None:
            if grupos and linha.strip() and not linha.startswith("-----"):
                grupos[-1][1].append(linha)
            continue
        if not grupos or grupos[-1][0]["pid"] != entry["pid"]:
            grupos.append((entry, []))
        grupos[-1][1].append(linha)
    reports = []
    for i, (primeiro, linhas) in enumerate(grupos):
        corpo = "\n".join(linhas) + "\n"
        achado = _JAVA_PROCESS.search(corpo) or _NATIVE_PROCESS.search(corpo)
        processo = achado.group(1) if achado else (primeiro["tag"] or str(primeiro["pid"]))
        carimbo = primeiro["time"][:19]
        reports.append({
            "path": f"{CRASH_PREFIX}{i}",
            "name": f"crash-{re.sub(r'[^A-Za-z0-9._-]', '_', processo)}-{carimbo.replace(':', '').replace(' ', '-')}.txt",
            "process": processo,
            "size": len(corpo.encode("utf-8")),
            "modified": carimbo,
            "text": corpo,
        })
    return reports


def bugreport_percent(line: str) -> int | None:
    m = _PROGRESS.search(line)
    return min(100, int(m.group(1))) if m else None
