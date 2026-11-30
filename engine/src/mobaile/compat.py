"""O que muda entre macOS, Linux e Windows, num lugar só.

O motor nasceu no macOS e usava direto `O_NOFOLLOW`, `fchmod`, `getuid`,
`os.killpg` e `signal.SIGKILL`. No Windows nada disso existe, e só um
`signal.SIGKILL` no nível do módulo já impedia o motor de subir (ADR 0009).

Regra: módulo do motor não testa `sys.platform` nem chama API de um sistema
só. Pede aqui. Cada função diz o que garante em cada sistema. Quando o
Windows não tem a garantia (permissão 0600, por exemplo), ela é cumprida de
outro jeito ou dita em voz alta no comentário. Nunca some em silêncio.

Os testes simulam o Windows trocando `IS_WINDOWS` e apagando os atributos
POSIX (`tests/unit/test_compat.py`). A prova de verdade é o job
`windows-latest` do CI.
"""

from __future__ import annotations

import contextlib
import errno
import logging
import os
import shutil
import signal
import subprocess
import sys
import weakref
from collections.abc import Callable
from pathlib import Path

logger = logging.getLogger(__name__)

IS_WINDOWS = sys.platform == "win32"
IS_MACOS = sys.platform == "darwin"

# Flag ausente vale 0: o `os.open` continua igual, só sem aquela garantia.
# Quem depende dela confere antes com `is_link_like`.
O_NOFOLLOW: int = getattr(os, "O_NOFOLLOW", 0)
O_DIRECTORY: int = getattr(os, "O_DIRECTORY", 0)
# No Windows, `os.open` sem O_BINARY traduz `\n` em `\r\n` ao gravar.
O_BINARY: int = getattr(os, "O_BINARY", 0)

# Degrau final da parada. O Windows não tem SIGKILL: lá a parada forçada é
# `taskkill /F` (ver `signal_process_group`).
SIGKILL: int = getattr(signal, "SIGKILL", signal.SIGTERM)


def executable_name(name: str) -> str:
    """`adb` vira `adb.exe` no Windows."""
    return f"{name}.exe" if IS_WINDOWS and not name.lower().endswith(".exe") else name


def current_uid() -> int | None:
    """UID do processo, ou `None` onde não há (Windows usa ACL, não UID)."""
    getuid = getattr(os, "getuid", None)
    return getuid() if getuid is not None else None


def fchmod(fd: int, mode: int) -> None:
    """Permissão pelo descritor onde o sistema tem permissão POSIX.

    No Windows não faz nada: o arquivo herda a ACL da pasta, que no perfil do
    usuário (`%LOCALAPPDATA%`) já é só dele, do SYSTEM e dos administradores.
    """
    if not IS_WINDOWS and hasattr(os, "fchmod"):
        os.fchmod(fd, mode)


def chmod(path: Path, mode: int) -> None:
    """Como `fchmod`, pelo caminho. No Windows, `chmod` só liga o somente leitura."""
    if not IS_WINDOWS:
        path.chmod(mode)


def is_link_like(path: Path) -> bool:
    """Link simbólico, ou junção do NTFS, que funciona igual para quem ataca."""
    if path.is_symlink():
        return True
    is_junction = getattr(path, "is_junction", None)  # Python 3.12+
    return bool(is_junction and is_junction())


def open_no_follow(path, flags: int, mode: int = 0o600) -> int:
    """`os.open` que recusa link simbólico (e junção) no último componente.

    POSIX: `O_NOFOLLOW`, sem janela entre conferir e abrir. Windows: confere o
    caminho antes (`ELOOP`) e abre em binário; criar link lá pede privilégio
    de administrador ou o Modo de Desenvolvedor.
    """
    caminho = Path(path)
    if IS_WINDOWS and is_link_like(caminho):
        raise OSError(errno.ELOOP, "Link recusado", str(caminho))
    return os.open(caminho, flags | O_NOFOLLOW | O_BINARY, mode)


def is_executable(path) -> bool:
    """Arquivo que o sistema executa.

    POSIX: bit de execução. Windows: o `os.access(X_OK)` diz sim para qualquer
    arquivo, então vale a extensão (`PATHEXT`: .exe, .bat, .cmd, .com…).
    """
    caminho = os.fspath(path)
    if not os.path.isfile(caminho):
        return False
    if IS_WINDOWS:
        extensoes = os.environ.get("PATHEXT", ".COM;.EXE;.BAT;.CMD").lower().split(";")
        return os.path.splitext(caminho)[1].lower() in extensoes
    return os.access(caminho, os.X_OK)


def venv_python_candidates(venv: Path) -> list[Path]:
    """Onde mora o Python de um venv: `Scripts\\python.exe` no Windows, `bin/python` fora dele."""
    posix = [venv / "bin" / "python", venv / "bin" / "python3"]
    return [venv / "Scripts" / "python.exe", *posix] if IS_WINDOWS else posix


def owned_by_me(info: os.stat_result) -> bool:
    """O arquivo é deste usuário? No Windows (sem UID) vale a ACL do perfil."""
    uid = current_uid()
    return uid is None or info.st_uid == uid


def user_logs_dir() -> Path:
    """Onde cada sistema espera os logs de um app do usuário.

    Lê `sys.platform` na hora, e não `IS_MACOS`: os testes trocam o sistema.
    """
    if sys.platform == "darwin":
        return Path.home() / "Library" / "Logs" / "Mo baile"
    if sys.platform == "win32":
        return local_app_data() / "Mo baile" / "Logs"
    return Path.home() / ".mobaile" / "logs"


def local_app_data() -> Path:
    """`%LOCALAPPDATA%` no Windows (pasta do usuário que não vai para a rede)."""
    raw = os.environ.get("LOCALAPPDATA")
    return Path(raw) if raw else Path.home() / "AppData" / "Local"


def tool_candidates(name: str, *, sdk_subdir: str | None = None) -> list[str]:
    """Caminhos onde procurar uma ferramenta de linha de comando, em ordem.

    O PATH vem primeiro. Depois vêm os lugares em que o instalador de cada
    sistema deixa a ferramenta. `sdk_subdir` é a pasta dentro do Android SDK
    (`platform-tools` para o adb, `emulator` para o emulador).
    """
    exe = executable_name(name)
    candidates: list[str | None] = [shutil.which(name)]
    sdk_roots: list[Path] = []
    for var in ("ANDROID_HOME", "ANDROID_SDK_ROOT"):
        raw = os.environ.get(var)
        if raw:
            sdk_roots.append(Path(raw))
    if IS_WINDOWS:
        sdk_roots.append(local_app_data() / "Android" / "Sdk")
        # O winget instala pacotes "portáteis" (scrcpy, platform-tools) aqui
        # e põe um atalho em Links. O PATH só vale para terminal aberto depois.
        links = local_app_data() / "Microsoft" / "WinGet" / "Links"
        candidates.append(str(links / exe))
        packages = local_app_data() / "Microsoft" / "WinGet" / "Packages"
        if packages.is_dir():
            with contextlib.suppress(OSError):
                candidates.extend(str(p) for p in sorted(packages.glob(f"*/**/{exe}"))[:5])
        candidates.append(str(Path(os.environ.get("PROGRAMFILES", r"C:\Program Files")) / name / exe))
    else:
        candidates += [f"/opt/homebrew/bin/{name}", f"/usr/local/bin/{name}"]
        if IS_MACOS:
            sdk_roots.append(Path.home() / "Library" / "Android" / "sdk")
        else:
            sdk_roots.append(Path.home() / "Android" / "Sdk")
    if sdk_subdir:
        candidates += [str(root / sdk_subdir / exe) for root in sdk_roots]
    vistos: list[str] = []
    for item in candidates:
        if item and item not in vistos:
            vistos.append(item)
    return vistos


def find_tool(name: str, *, sdk_subdir: str | None = None) -> str | None:
    """Primeiro candidato que existe e executa, ou `None`."""
    for path in tool_candidates(name, sdk_subdir=sdk_subdir):
        if os.path.isfile(path) and os.access(path, os.X_OK):
            return path
    return None


# ------------------------------------------------------------------ processos


def new_process_group_kwargs() -> dict:
    """Argumentos do `Popen` para o filho nascer em grupo próprio.

    POSIX: sessão nova, e o grupo inteiro (netos inclusive) recebe o sinal.
    Windows: grupo de console novo, que é o que permite mandar CTRL_BREAK só
    para ele sem derrubar o motor.
    """
    if IS_WINDOWS:
        return {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP}
    return {"start_new_session": True}


def track_process_group(process: subprocess.Popen) -> None:
    """Põe o processo num grupo que se encerra inteiro, netos inclusive.

    POSIX: nada a fazer, `new_process_group_kwargs()` já deu a sessão própria.
    Windows: um Job Object. Sem ele, um neto (o Appium que o projeto subiu)
    sobrevivia ao processo principal, segurava o pipe da saída, e a Execução
    nunca terminava. O neto criado antes da atribuição (milissegundos depois
    do início) fica de fora; o `taskkill /T` cobre esse caso enquanto o
    principal vive.
    """
    if not IS_WINDOWS:
        return
    job = _winjob.create()
    if job and _winjob.assign(job, process):
        process._mobaile_job = job  # type: ignore[attr-defined]
        weakref.finalize(process, _winjob.close, job)
    elif job:
        _winjob.close(job)


def interruptible_kwargs() -> dict:
    """Argumentos do `Popen` para `interrupt_process` funcionar no Windows.

    No POSIX não muda nada (o SIGINT vai só ao processo). No Windows o filho
    precisa de grupo de console próprio para receber o CTRL_BREAK.
    """
    return {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if IS_WINDOWS else {}


def interrupt_process(process: subprocess.Popen) -> None:
    """Pede para o processo terminar limpo (o MP4 fechar o índice, o behave o cenário).

    POSIX: SIGINT. Windows: CTRL_BREAK_EVENT, que só chega se o filho nasceu
    com `new_process_group_kwargs()`. Sem grupo próprio, cai no `terminate`.
    """
    if IS_WINDOWS:
        try:
            process.send_signal(signal.CTRL_BREAK_EVENT)
        except (OSError, ValueError):
            process.terminate()
    else:
        process.send_signal(signal.SIGINT)


def group_alive(process: subprocess.Popen) -> bool:
    """O grupo do processo ainda tem alguém vivo?

    No Windows não há como perguntar pelo grupo sem API nativa. Vale o
    processo principal, e `signal_process_group` usa `taskkill /T`, que leva
    a árvore inteira.
    """
    process.poll()
    if IS_WINDOWS:
        job = getattr(process, "_mobaile_job", None)
        if job:
            return _winjob.active_processes(job) > 0
        return process.returncode is None
    try:
        os.killpg(process.pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


# Degraus da parada de um grupo: (nome, prazo em segundos).
STOP_LADDER: tuple[tuple[str, float], ...] = (("interrupt", 3.0), ("terminate", 3.0), ("kill", 2.0))


def signal_process_group(process: subprocess.Popen, step: str) -> None:
    """Um degrau da parada do grupo: `interrupt`, `terminate` ou `kill`.

    POSIX: SIGINT, SIGTERM e SIGKILL no grupo. Windows: CTRL_BREAK, depois
    `taskkill /T` e por fim `taskkill /T /F`, que levam a árvore de processos.
    Levanta `ProcessLookupError` se o grupo já acabou e `PermissionError` se
    não puder sinalizar.
    """
    if IS_WINDOWS:
        if step == "interrupt":
            interrupt_process(process)
            return
        if process.poll() is None:
            _taskkill(process.pid, force=step == "kill")
        job = getattr(process, "_mobaile_job", None)
        if step == "kill" and job:
            # A árvore inteira, mesmo com o principal já fora: só o job alcança
            # o neto que ficou órfão.
            _winjob.terminate(job)
        return
    sinal = {"interrupt": signal.SIGINT, "terminate": signal.SIGTERM, "kill": SIGKILL}[step]
    os.killpg(process.pid, sinal)


def _taskkill(pid: int, *, force: bool) -> None:
    args = ["taskkill", "/PID", str(pid), "/T"]
    if force:
        args.append("/F")
    try:
        subprocess.run(args, capture_output=True, timeout=10, check=False)
    except (OSError, subprocess.SubprocessError) as exc:
        logger.warning("taskkill falhou para %s: %s", pid, exc)


def install_stop_handler(callback: Callable[[], None]) -> None:
    """Liga `callback` ao pedido de parada do sistema, sem levantar exceção.

    POSIX: SIGTERM. Windows: SIGTERM só chega por `signal.raise_signal`, e o
    que o sistema manda a um processo de console é CTRL_BREAK (SIGBREAK). O
    front do Windows fecha o stdin e manda `engine.shutdown`, que já bastam.
    Cada sinal recebido é ignorado dali em diante, para nada interromper o
    desmonte.
    """
    nomes = ["SIGTERM"] + (["SIGBREAK"] if IS_WINDOWS else [])
    sinais = [getattr(signal, nome) for nome in nomes if hasattr(signal, nome)]

    def tratar(_signum, _frame) -> None:
        for sinal in sinais:
            with contextlib.suppress(OSError, ValueError):
                signal.signal(sinal, signal.SIG_IGN)
        callback()

    for sinal in sinais:
        with contextlib.suppress(OSError, ValueError):
            signal.signal(sinal, tratar)


def configure_stdio_for_protocol() -> None:
    """stdin e stdout em UTF-8 e com `\\n` puro, em qualquer sistema.

    O Windows abre o console em cp1252 e troca `\\n` por `\\r\\n` na saída. O
    front lê uma mensagem por linha em UTF-8: acento virava lixo e o `\\r`
    sobrava no fim da linha.
    """
    for stream, kwargs in ((sys.stdin, {"encoding": "utf-8", "errors": "strict"}),
                           (sys.stdout, {"encoding": "utf-8", "newline": "\n"})):
        reconfigure = getattr(stream, "reconfigure", None)
        if reconfigure is not None:
            with contextlib.suppress(OSError, ValueError):
                reconfigure(**kwargs)


class _WinJob:
    """Job Object do Windows por ctypes (só a biblioteca padrão)."""

    _JOB_BASIC_ACCOUNTING = 1

    def __init__(self) -> None:
        self._k32 = None

    def _kernel32(self):
        if self._k32 is None:
            import ctypes
            from ctypes import wintypes

            k32 = ctypes.WinDLL("kernel32", use_last_error=True)
            k32.CreateJobObjectW.restype = wintypes.HANDLE
            k32.CreateJobObjectW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR]
            k32.AssignProcessToJobObject.restype = wintypes.BOOL
            k32.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
            k32.TerminateJobObject.restype = wintypes.BOOL
            k32.TerminateJobObject.argtypes = [wintypes.HANDLE, wintypes.UINT]
            k32.QueryInformationJobObject.restype = wintypes.BOOL
            k32.QueryInformationJobObject.argtypes = [
                wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]
            k32.CloseHandle.restype = wintypes.BOOL
            k32.CloseHandle.argtypes = [wintypes.HANDLE]

            class Accounting(ctypes.Structure):
                _fields_ = [
                    ("TotalUserTime", ctypes.c_int64), ("TotalKernelTime", ctypes.c_int64),
                    ("ThisPeriodTotalUserTime", ctypes.c_int64), ("ThisPeriodTotalKernelTime", ctypes.c_int64),
                    ("TotalPageFaultCount", wintypes.DWORD), ("TotalProcesses", wintypes.DWORD),
                    ("ActiveProcesses", wintypes.DWORD), ("TotalTerminatedProcesses", wintypes.DWORD),
                ]

            self._accounting = Accounting
            self._ctypes = ctypes
            self._k32 = k32
        return self._k32

    def create(self) -> int | None:
        try:
            return self._kernel32().CreateJobObjectW(None, None) or None
        except (OSError, AttributeError) as exc:
            logger.warning("Job Object indisponível: %s", exc)
            return None

    def assign(self, job: int, process: subprocess.Popen) -> bool:
        handle = getattr(process, "_handle", None)
        if handle is None:
            return False
        ok = bool(self._kernel32().AssignProcessToJobObject(job, int(handle)))
        if not ok:
            logger.warning("Não consegui pôr o processo %s num Job Object.", process.pid)
        return ok

    def active_processes(self, job: int) -> int:
        info = self._accounting()
        ok = self._kernel32().QueryInformationJobObject(
            job, self._JOB_BASIC_ACCOUNTING, self._ctypes.byref(info), self._ctypes.sizeof(info), None)
        return int(info.ActiveProcesses) if ok else 0

    def terminate(self, job: int) -> None:
        self._kernel32().TerminateJobObject(job, 1)

    def close(self, job: int) -> None:
        with contextlib.suppress(OSError):
            self._kernel32().CloseHandle(job)


_winjob = _WinJob()
