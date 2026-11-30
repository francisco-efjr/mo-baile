"""Escrita segura de artefatos executáveis e pasta dos logs.

O gerador de fluxos produz um script Python e o executa. Escrever esse script
na raiz do projeto com permissão 0755 significa colocar código executável num
caminho previsível, gravável por qualquer processo do usuário, entre a escrita
e a execução. Aqui ele vai para um diretório por sessão, criado com 0700 e
arquivo 0600 — a execução é feita via `sys.executable <script>`, que não exige
bit de execução.

Log de diagnóstico também é dado sensível: leva URL, nome de tela e caminho
do usuário. `logs_dir()` é a pasta única dos logs do motor, só do dono.
"""

from __future__ import annotations

import contextlib
import errno
import os
import secrets
import stat
import tempfile
import time
from pathlib import Path

from mobaile import compat

_DIR_NAME = "mobaile-runtime"
_LOG_DIR_ENV = "MOBAILE_LOG_DIR"


def secure_runtime_dir() -> Path:
    """Diretório privado da sessão (0700), criado sob demanda."""
    uid = compat.current_uid()
    # No Windows o temporário já é do usuário (`%LOCALAPPDATA%\\Temp`, com ACL
    # só dele): não há UID para separar, nem modo 0700 para conferir.
    base = Path(tempfile.gettempdir()) / (f"{_DIR_NAME}-{uid}" if uid is not None else _DIR_NAME)
    if compat.is_link_like(base):
        raise OSError(f"Pasta de execução recusada (link): {base}")
    base.mkdir(mode=0o700, exist_ok=True)
    # Se já existia com permissão frouxa, corrige.
    if not compat.IS_WINDOWS and stat.S_IMODE(base.stat().st_mode) != 0o700:
        base.chmod(0o700)
    return base


def logs_dir() -> Path:
    """Pasta dos logs do motor (0700), criada sob demanda.

    `MOBAILE_LOG_DIR` manda quando definida (testes e quem quer o log noutro
    lugar). Sem ela: `~/Library/Logs/Mo baile` no macOS, onde o Console.app
    procura, `%LOCALAPPDATA%\\Mo baile\\Logs` no Windows e `~/.mobaile/logs`
    no Linux.

    Levanta `OSError` se o caminho for symlink, não for pasta ou for de outro
    usuário: seguir um symlink plantado mandaria o log, e o `chmod`, para o
    destino que outro processo escolheu. Quem chama decide o que fazer sem log.
    """
    override = os.environ.get(_LOG_DIR_ENV)
    base = Path(override).expanduser() if override else compat.user_logs_dir()
    if not compat.is_link_like(base):
        base.mkdir(mode=0o700, parents=True, exist_ok=True)
    if compat.IS_WINDOWS:
        # Sem O_NOFOLLOW nem dono por UID: confere link e junção pelo caminho.
        # A pasta fica no perfil do usuário, que só ele (e o sistema) escreve.
        if compat.is_link_like(base) or not base.is_dir():
            raise OSError(f"Pasta de logs recusada (link ou não é pasta): {base}")
        return base
    # Conferido pelo descritor, e não pelo caminho: O_NOFOLLOW recusa o
    # symlink (inclusive um trocado depois do mkdir) e O_DIRECTORY recusa
    # arquivo no lugar da pasta; fstat e fchmod agem no que foi aberto.
    fd = os.open(base, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        info = os.fstat(fd)
        if info.st_uid != os.getuid():
            raise OSError(f"Pasta de logs recusada (de outro usuário): {base}")
        # mkdir não muda pasta que já existia, e o umask pode ter afrouxado a nova.
        if stat.S_IMODE(info.st_mode) != 0o700:
            os.fchmod(fd, 0o700)
    finally:
        os.close(fd)
    return base


def sweep_orphan_runner_scripts(max_age_s: float = 600.0) -> int:
    """Apaga `flow_runner_*.py` esquecidos em `secure_runtime_dir()`.

    O script do fluxo embute o texto digitado e é apagado ao fim da execução,
    mas sobra se o motor morrer por SIGKILL. Só sai o que tem mais de
    `max_age_s` (10 min): um recente pode ser de uma execução que acabou de
    começar. Um mais velho que ainda esteja rodando já foi lido inteiro pelo
    interpretador, e apagar o arquivo não o interrompe. Devolve quantos saíram.
    """
    limite = time.time() - max_age_s
    apagados = 0
    for caminho in secure_runtime_dir().glob("flow_runner_*.py"):
        try:
            info = caminho.lstat()
            if stat.S_ISREG(info.st_mode) and info.st_mtime < limite:
                caminho.unlink()
                apagados += 1
        except OSError:
            continue  # sumiu entre o glob e o unlink, ou não é nosso para apagar
    return apagados


def write_executable_script(content: str, filename: str = "flow_runner.py") -> Path:
    """Grava o script com 0600 e devolve o caminho absoluto."""
    target = secure_runtime_dir() / filename
    # O_NOFOLLOW evita seguir um symlink plantado por outro processo.
    if compat.is_link_like(target):
        raise OSError(errno.ELOOP, "Script recusado (link)", str(target))
    flags = os.O_WRONLY | os.O_CREAT | os.O_TRUNC | compat.O_NOFOLLOW
    fd = os.open(target, flags, 0o600)
    # fdopen assume a posse do descritor: o `with` fecha em erro e em sucesso.
    with os.fdopen(fd, "w", encoding="utf-8") as handle:
        handle.write(content)
    compat.chmod(target, 0o600)
    return target


def write_file_atomic(target: Path, data: bytes) -> None:
    """Grava `data` em `target` sem seguir link simbolico nem deixar arquivo pela metade.

    Tudo acontece relativo a pasta aberta com `O_NOFOLLOW | O_DIRECTORY`: o
    temporario nasce com `O_EXCL | O_NOFOLLOW` (nome novo, nunca um link
    plantado) e entra no lugar do arquivo com `os.replace`, um rename atomico
    que troca o nome e nao segue link. Se o motor cair no meio, o arquivo velho
    continua inteiro. Um link simbolico no lugar do arquivo e recusado, e um
    arquivo sem permissao de escrita tambem: o rename passaria por cima dele.
    Mantem o modo do arquivo existente. Levanta `OSError`.

    O Windows nao tem `dir_fd` nem `O_NOFOLLOW`: la a mesma sequencia corre
    pelo caminho (`_write_file_atomic_by_path`), conferindo link e juncao antes.
    """
    if compat.IS_WINDOWS:
        _write_file_atomic_by_path(target, data)
        return
    pasta = os.open(target.parent, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        modo = 0o644
        try:
            info = os.stat(target.name, dir_fd=pasta, follow_symlinks=False)
        except FileNotFoundError:
            info = None
        if info is not None:
            if stat.S_ISLNK(info.st_mode) or not stat.S_ISREG(info.st_mode):
                raise OSError(errno.ELOOP, "Nao e um arquivo comum", str(target))
            if not info.st_mode & stat.S_IWUSR:
                raise PermissionError(errno.EACCES, "Arquivo protegido contra gravacao", str(target))
            modo = stat.S_IMODE(info.st_mode)
        temporario = f".{target.name}.{secrets.token_hex(6)}.tmp"
        fd = os.open(temporario, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=pasta)
        try:
            with os.fdopen(fd, "wb") as saida:
                saida.write(data)
                saida.flush()
                os.fsync(saida.fileno())
                os.fchmod(saida.fileno(), modo)
            os.replace(temporario, target.name, src_dir_fd=pasta, dst_dir_fd=pasta)
        except BaseException:
            with contextlib.suppress(OSError):
                os.unlink(temporario, dir_fd=pasta)
            raise
    finally:
        os.close(pasta)


def _write_file_atomic_by_path(target: Path, data: bytes) -> None:
    """`write_file_atomic` sem `dir_fd`: a pasta e o arquivo sao conferidos pelo caminho.

    Fica uma janela entre a conferencia e o `os.replace`, que o `dir_fd` fecha
    no POSIX. No Windows, criar link simbolico pede privilegio de
    administrador ou o Modo de Desenvolvedor, o que estreita quem pode usa-la.
    """
    pasta = target.parent
    if compat.is_link_like(pasta) or not pasta.is_dir():
        raise OSError(errno.ELOOP, "Pasta recusada (link ou nao e pasta)", str(pasta))
    try:
        info = target.lstat()
    except FileNotFoundError:
        info = None
    if info is not None:
        if compat.is_link_like(target) or not stat.S_ISREG(info.st_mode):
            raise OSError(errno.ELOOP, "Nao e um arquivo comum", str(target))
        if not info.st_mode & stat.S_IWUSR:
            raise PermissionError(errno.EACCES, "Arquivo protegido contra gravacao", str(target))
    temporario = pasta / f".{target.name}.{secrets.token_hex(6)}.tmp"
    fd = os.open(temporario, os.O_WRONLY | os.O_CREAT | os.O_EXCL | compat.O_BINARY, 0o600)
    try:
        with os.fdopen(fd, "wb") as saida:
            saida.write(data)
            saida.flush()
            os.fsync(saida.fileno())
        os.replace(temporario, target)
    except BaseException:
        with contextlib.suppress(OSError):
            temporario.unlink()
        raise
