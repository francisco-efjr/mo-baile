"""WebDriverAgent num iPhone fisico, sem Mac e sem Xcode.

No Mac o WDA sobe pelo Appium XCUITest, que compila o projeto no Xcode. No
Windows nao ha Xcode: o caminho gratuito e o dono assinar o WDA com o proprio
Apple ID (Sideloadly, vale 7 dias), instalar no iPhone e o motor so LANCAR o
runner ja instalado. Depois disso as portas 8100 (HTTP do WDA) e 9100 (MJPEG)
sao repassadas para este computador e o `IOSBridge` funciona sem mudar nada.

Ferramentas, sempre como processo filho e nunca importadas no motor:

- pymobiledevice3 (GPL), pelo `sys.executable -m pymobiledevice3`. Preferido:
  no iOS 17.4+ ele monta sozinho o tunel em espaco de usuario, sem wintun e sem
  administrador.
- go-ios (MIT, `ios.exe`), plano B quando o pymobiledevice3 nao esta instalado
  e o executavel existe (PATH, `MOBAILE_GO_IOS` ou `MOBAILE_TOOLS_DIR`).

Etapas do `start`: modo de desenvolvedor, imagem de desenvolvedor (DDI), achar
o runner instalado, lancar o runner (filho vivo), repassar 8100 e 9100 (dois
filhos vivos), esperar `GET /status`. O `stop` encerra os filhos pelo grupo
(`compat`), netos inclusive.

Validade da assinatura: a data real vem do perfil de provisionamento instalado
(`provision list`, campo `ExpirationDate`). Sem ele, vale a estimativa de 7
dias a partir da primeira vez que este runner respondeu neste aparelho. O
registro mora no diretorio de dados do motor.
"""

from __future__ import annotations

import contextlib
import datetime as dt
import importlib.util
import json
import logging
import math
import os
import re
import subprocess
import sys
import tempfile
import threading
import time
from collections.abc import Callable
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

from mobaile import compat
from mobaile.domain.errors import EngineError, InvalidInputError, RequestCancelledError, ToolNotFoundError
from mobaile.security import validate_device_id

logger = logging.getLogger(__name__)

# Conta gratuita da Apple: o perfil de provisionamento vale 7 dias.
FREE_ACCOUNT_DAYS = 7
# A interface avisa quando faltar isto ou menos.
WARN_DAYS = 2
WDA_PORT = 8100
MJPEG_PORT = 9100
START_TIMEOUT_S = 90.0
# Comandos curtos (status, listar apps, montar DDI). Montar a DDI do iOS 17+
# baixa a imagem e pede a assinatura ao servidor da Apple: pode levar minutos.
QUICK_TIMEOUT_S = 60
MOUNT_TIMEOUT_S = 300
POLL_S = 0.5
STATE_FILE = "wda_assinaturas.json"

INSTALL_HINT = f"Instale com: {sys.executable} -m pip install pymobiledevice3"
# O sinal de caminho e o mesmo que o proprio iOS usa nos Ajustes.
DEV_MODE_PATH = "Ajustes › Privacidade e Segurança › Modo de desenvolvedor"  # noqa: RUF001

MSG_NO_TOOL = (
    "Para usar o iPhone sem Mac, o motor precisa do pymobiledevice3 (ou do go-ios). " + INSTALL_HINT
)
MSG_NO_WDA = (
    "Instale o WebDriverAgent assinado com seu Apple ID (Impactor ou Sideloadly) no iPhone e tente de novo. "
    "O motor procura um app cujo identificador termina em .xctrunner."
)
MSG_EXPIRED = "A assinatura do WebDriverAgent venceu (Apple ID grátis vale 7 dias). Assine de novo."
MSG_UNTRUSTED = (
    "O iPhone ainda não confia no seu Apple ID de desenvolvedor. Abra Ajustes › Geral › "  # noqa: RUF001
    "VPN e Gerenciamento de Dispositivos, toque no seu Apple ID e em Confiar."
)
MSG_DEV_MODE_OFF = (
    f"Ligue o Modo de desenvolvedor no iPhone: {DEV_MODE_PATH}. O iPhone reinicia; "
    "depois confirme em Ativar e tente de novo."
)
MSG_LOCKED = "Desbloqueie o iPhone e tente de novo."
MSG_NOT_PAIRED = "O iPhone não confia neste computador. Conecte o cabo, toque em \"Confiar\" e tente de novo."
MSG_NOT_CONNECTED = "Nenhum iPhone conectado por cabo com esse identificador."
MSG_DDI_NET = (
    "Não consegui montar a imagem de desenvolvedor do iPhone. No iOS 17 ou mais novo ela é baixada e "
    "assinada pela Apple: confira a internet e tente de novo."
)
MSG_PORT_BUSY = "A porta {port} deste computador já está em uso. Feche o programa que a ocupa e tente de novo."
MSG_TIMEOUT = (
    "O WebDriverAgent foi lançado, mas não respondeu em {s} s. Deixe o iPhone desbloqueado com a tela "
    "acesa e tente de novo."
)

# Trechos da saida das ferramentas -> mensagem. Ordem importa: o primeiro que
# casar vence. A saida e lida em minusculas.
_ERROR_RULES: tuple[tuple[tuple[str, ...], str], ...] = (
    (("is not installed", "appnotinstallederror", "app not installed", "no app with bundle"), MSG_NO_WDA),
    (("explicitly trusted", "untrusted developer", "not trusted"), MSG_UNTRUSTED),
    (("profile has expired", "expired", "invalid code signature", "could not be verified",
      "a valid provisioning profile"), MSG_EXPIRED),
    (("passcode set",), f"O iPhone tem código de bloqueio, então o motor não consegue ligar o Modo de "
                        f"desenvolvedor sozinho. Ligue em {DEV_MODE_PATH}."),
    (("developer mode is disabled", "developermodeisnotenabled", "developer mode is not enabled"),
     MSG_DEV_MODE_OFF),
    (("password protected", "passwordrequired", "device is locked"), MSG_LOCKED),
    (("not paired", "pairing dialog", "user denied pairing", "notpaired"), MSG_NOT_PAIRED),
    (("device is not connected", "no device", "device not found", "devicenotfound"), MSG_NOT_CONNECTED),
    (("failed to query developerdiskimage", "unable to find the correct developerdiskimage",
      "urlerror"), MSG_DDI_NET),
    (("address already in use", "only one usage of each socket address", "errno 10048", "errno 98"),
     "PORT_BUSY"),
)

# UDID de aparelho: 8-16 hex (A12 em diante, com ou sem o hifen que o Windows
# tira) ou 40 hex (aparelhos antigos). Simulador e UUID (8-4-4-4-12).
# Bundle id aceito do RPC e da saida das ferramentas. Comeca com letra ou
# digito: nunca vira opcao (`--algo`) na linha de comando do filho.
BUNDLE_ID_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{2,199}$")


def valid_bundle_id(bundle_id: object) -> bool:
    return isinstance(bundle_id, str) and bool(BUNDLE_ID_RE.match(bundle_id))


_PHYSICAL_UDID = re.compile(r"^(?:[0-9A-Fa-f]{8}-?[0-9A-Fa-f]{16}|[0-9A-Fa-f]{40})$")


def is_physical_udid(udid: str | None) -> bool:
    return bool(udid) and bool(_PHYSICAL_UDID.match(str(udid)))


def friendly_error(output: str, *, port: int | None = None) -> str | None:
    """Mensagem para a pessoa a partir da saida da ferramenta, ou `None`."""
    texto = (output or "").lower()
    for trechos, mensagem in _ERROR_RULES:
        if any(t in texto for t in trechos):
            if mensagem == "PORT_BUSY":
                return MSG_PORT_BUSY.format(port=port or "do WDA")
            return mensagem
    return None


def _tail(text: str, limit: int = 600) -> str:
    text = (text or "").strip()
    return text[-limit:]


# ---------------------------------------------------------------- ferramentas


def pymobiledevice3_available() -> bool:
    """pymobiledevice3 instalado e inteiro.

    No pacote arm64 do Windows o `lzfse` e o `pylzss` (extensoes em C) nao tem
    roda: sem eles a montagem da DDI e o xcuitest quebram no meio. Ai vale o
    go-ios.
    """
    return all(importlib.util.find_spec(m) is not None for m in ("pymobiledevice3", "lzfse", "pylzss"))


def find_go_ios() -> str | None:
    """`ios.exe` do go-ios: variavel, pasta de ferramentas do app ou PATH."""
    direto = os.environ.get("MOBAILE_GO_IOS")
    if direto and compat.is_executable(direto):
        return direto
    pasta = os.environ.get("MOBAILE_TOOLS_DIR")
    if pasta:
        for candidato in (Path(pasta) / compat.executable_name("ios"),
                          Path(pasta) / "go-ios" / compat.executable_name("ios")):
            if compat.is_executable(candidato):
                return str(candidato)
    return compat.find_tool("go-ios") or compat.find_tool("ios")


class Pmd3Commands:
    """Linhas de comando do pymobiledevice3 11.x (conferidas no codigo-fonte)."""

    name = "pymobiledevice3"

    def __init__(self, python: str | None = None) -> None:
        self.python = python or sys.executable

    def _base(self, *args: str) -> list[str]:
        return [self.python, "-m", "pymobiledevice3", *args]

    def dev_mode_status(self, udid: str) -> list[str]:
        return self._base("amfi", "developer-mode-status", "--udid", udid)

    def enable_dev_mode(self, udid: str) -> list[str]:
        return self._base("amfi", "enable-developer-mode", "--udid", udid)

    def reveal_dev_mode(self, udid: str) -> list[str]:
        return self._base("amfi", "reveal-developer-mode", "--udid", udid)

    def mount_ddi(self, udid: str) -> list[str]:
        return self._base("mounter", "auto-mount", "--udid", udid)

    def list_apps(self, udid: str) -> list[str]:
        return self._base("apps", "list", "--type", "User", "--udid", udid)

    def list_profiles(self, udid: str) -> list[str]:
        return self._base("provision", "list", "--udid", udid)

    def launch(self, udid: str, bundle_id: str) -> list[str]:
        # `--` antes do posicional (o Click aceita; conferido no 11.72): mesmo
        # um id estranho nunca e lido como opcao.
        return self._base("developer", "dvt", "xcuitest", "--udid", udid, "--", bundle_id)

    def forward(self, udid: str, local: int, device: int) -> list[str]:
        return self._base("usbmux", "forward", str(local), str(device), "--udid", udid)

    def tunnel(self, _udid: str) -> list[str] | None:
        # O `developer` cria o tunel userspace sozinho no iOS 17+.
        return None

    def env(self, udid: str) -> dict[str, str]:
        env = dict(os.environ)
        env.update({"NO_COLOR": "1", "PYMOBILEDEVICE3_UDID": udid, "PYTHONIOENCODING": "utf-8"})
        return env


class GoIOSCommands:
    """Linhas de comando do go-ios (plano B)."""

    name = "go-ios"

    def __init__(self, exe: str) -> None:
        self.exe = exe

    def dev_mode_status(self, udid: str) -> list[str] | None:
        return None  # o go-ios nao tem leitura confiavel do estado: a falha do runwda diz

    def enable_dev_mode(self, udid: str) -> list[str]:
        return [self.exe, "devmode", "enable", f"--udid={udid}"]

    def reveal_dev_mode(self, udid: str) -> list[str] | None:
        return None

    def mount_ddi(self, udid: str) -> list[str]:
        return [self.exe, "image", "auto", f"--udid={udid}"]

    def list_apps(self, udid: str) -> list[str]:
        return [self.exe, "apps", f"--udid={udid}"]

    def list_profiles(self, udid: str) -> list[str] | None:
        return None

    def launch(self, udid: str, bundle_id: str) -> list[str]:
        return [self.exe, "runwda", f"--bundleid={bundle_id}", f"--testrunnerbundleid={bundle_id}",
                "--xctestconfig=WebDriverAgentRunner.xctest", f"--udid={udid}"]

    def forward(self, udid: str, local: int, device: int) -> list[str]:
        return [self.exe, "forward", str(local), str(device), f"--udid={udid}"]

    def tunnel(self, _udid: str) -> list[str] | None:
        # iOS 17.4+: tunel em espaco de usuario, sem wintun. Em iOS antigo ele
        # sai sozinho e isso nao e erro.
        return [self.exe, "tunnel", "start", "--userspace"]

    def env(self, _udid: str) -> dict[str, str]:
        return dict(os.environ)


def default_commands() -> Pmd3Commands | GoIOSCommands:
    if pymobiledevice3_available():
        return Pmd3Commands()
    exe = find_go_ios()
    if exe:
        return GoIOSCommands(exe)
    raise ToolNotFoundError(MSG_NO_TOOL, detail=INSTALL_HINT)


# ------------------------------------------------------------ leitura de saida


def parse_bool(stdout: str) -> bool | None:
    for linha in reversed((stdout or "").strip().splitlines()):
        valor = linha.strip().lower()
        if valor in ("true", "false"):
            return valor == "true"
    return None


def _json_from(stdout: str) -> Any:
    texto = (stdout or "").strip()
    if not texto:
        return None
    with contextlib.suppress(json.JSONDecodeError):
        return json.loads(texto)
    # Alguma linha de log antes do JSON: procura o primeiro `{`/`[`.
    for i, ch in enumerate(texto):
        if ch in "[{":
            with contextlib.suppress(json.JSONDecodeError):
                return json.loads(texto[i:])
    return None


def find_runner_bundle(stdout: str) -> list[str]:
    """Runners de WDA instalados, melhor candidato primeiro.

    Aceita o JSON do `apps list` (dicionario por bundle id) e o do go-ios
    (lista de dicionarios com `CFBundleIdentifier`); sem JSON, procura no texto.
    """
    dados = _json_from(stdout)
    apps: dict[str, dict] = {}
    if isinstance(dados, dict):
        apps = {str(k): (v if isinstance(v, dict) else {}) for k, v in dados.items()}
    elif isinstance(dados, list):
        for item in dados:
            if isinstance(item, dict) and item.get("CFBundleIdentifier"):
                apps[str(item["CFBundleIdentifier"])] = item
    else:
        for achado in re.findall(r"[\w.\-]*xctrunner[\w.\-]*", stdout or "", flags=re.IGNORECASE):
            apps.setdefault(achado, {})

    def nota(bundle: str) -> int | None:
        info = apps[bundle]
        nomes = " ".join(str(info.get(k, "")) for k in ("CFBundleName", "CFBundleDisplayName", "CFBundleExecutable"))
        tem_runner = "xctrunner" in bundle.lower()
        tem_wda = "webdriveragent" in bundle.lower() or "webdriveragent" in nomes.lower()
        if not tem_runner and not tem_wda:
            return None
        if bundle.lower().endswith(".xctrunner") and tem_wda:
            return 0
        if tem_runner and tem_wda:
            return 1
        return 2 if tem_runner else 3

    notas = {b: nota(b) for b in apps if valid_bundle_id(b)}
    return sorted((b for b, n in notas.items() if n is not None), key=lambda b: (notas[b], b))


def _parse_iso(valor: Any) -> dt.datetime | None:
    if isinstance(valor, dt.datetime):
        data = valor
    elif isinstance(valor, str) and valor:
        try:
            data = dt.datetime.fromisoformat(valor.replace("Z", "+00:00"))
        except ValueError:
            return None
    else:
        return None
    return data if data.tzinfo else data.replace(tzinfo=dt.timezone.utc)


def profile_expiration(stdout: str, bundle_id: str) -> dt.datetime | None:
    """`ExpirationDate` do perfil que cobre `bundle_id` (`provision list`).

    O perfil diz `application-identifier = TEAMID.bundle` (ou `TEAMID.*`).
    Perfil exato vence o curinga; entre iguais, o que vence mais tarde.
    """
    dados = _json_from(stdout)
    if not isinstance(dados, list):
        return None
    melhores: list[tuple[int, dt.datetime]] = []
    for perfil in dados:
        if not isinstance(perfil, dict):
            continue
        ent = perfil.get("Entitlements") or {}
        app_id = str(ent.get("application-identifier") or "")
        _, _, padrao = app_id.partition(".")
        if not padrao:
            continue
        if padrao == bundle_id:
            peso = 0
        elif padrao.endswith("*") and bundle_id.startswith(padrao[:-1]):
            peso = 1
        else:
            continue
        expira = _parse_iso(perfil.get("ExpirationDate"))
        if expira:
            melhores.append((peso, expira))
    if not melhores:
        return None
    menor_peso = min(p for p, _ in melhores)
    return max(e for p, e in melhores if p == menor_peso)


# -------------------------------------------------------- validade da assinatura


class SignatureStore:
    """Quando cada runner (aparelho + bundle) foi visto funcionando e quando vence."""

    def __init__(self, path: Callable[[], Path], now: Callable[[], dt.datetime] | None = None) -> None:
        self._path = path
        self._now = now or (lambda: dt.datetime.now(dt.timezone.utc))
        self._lock = threading.Lock()

    @staticmethod
    def key(udid: str, bundle_id: str) -> str:
        return f"{udid}|{bundle_id}"

    def _load(self) -> dict[str, dict]:
        try:
            dados = json.loads(self._path().read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return {}
        return dados if isinstance(dados, dict) else {}

    def _save(self, dados: dict[str, dict]) -> None:
        caminho = self._path()
        try:
            caminho.parent.mkdir(parents=True, exist_ok=True)
            temporario = caminho.with_suffix(".tmp")
            temporario.write_text(json.dumps(dados, ensure_ascii=False, indent=2), encoding="utf-8")
            os.replace(temporario, caminho)
        except OSError as exc:
            logger.warning("Nao consegui gravar a validade da assinatura do WDA: %s", exc)

    def record_success(self, udid: str, bundle_id: str, real_expiry: dt.datetime | None) -> dict[str, Any]:
        agora = self._now()
        with self._lock:
            dados = self._load()
            chave = self.key(udid, bundle_id)
            item = dados.get(chave) or {}
            visto = _parse_iso(item.get("first_seen"))
            # Funcionou depois do vencimento estimado: foi reassinado.
            if visto is None or visto + dt.timedelta(days=FREE_ACCOUNT_DAYS) < agora:
                visto = agora
            item = {"udid": udid, "bundle_id": bundle_id, "first_seen": visto.isoformat(),
                    "last_ok": agora.isoformat()}
            if real_expiry is not None:
                item["expires_at"] = real_expiry.isoformat()
                item["source"] = "provisioning_profile"
            else:
                item["expires_at"] = (visto + dt.timedelta(days=FREE_ACCOUNT_DAYS)).isoformat()
                item["source"] = "estimate_7_days"
            dados[chave] = item
            self._save(dados)
        return self.describe(item)

    def forget(self, udid: str, bundle_id: str) -> None:
        with self._lock:
            dados = self._load()
            if dados.pop(self.key(udid, bundle_id), None) is not None:
                self._save(dados)

    def latest_for(self, udid: str) -> dict[str, Any] | None:
        with self._lock:
            itens = [v for v in self._load().values() if isinstance(v, dict) and v.get("udid") == udid]
        if not itens:
            return None
        return self.describe(max(itens, key=lambda v: str(v.get("last_ok", ""))))

    def describe(self, item: dict) -> dict[str, Any]:
        expira = _parse_iso(item.get("expires_at"))
        if expira is None:
            return {"signature_days_left": None, "signature_expires_at": None,
                    "signature_source": None, "signature_warning": False}
        restante = (expira - self._now()).total_seconds() / 86400
        dias = max(0, math.floor(restante))
        return {
            "signature_days_left": dias,
            "signature_expires_at": expira.isoformat(),
            "signature_source": item.get("source"),
            "signature_warning": restante <= WARN_DAYS,
        }


# -------------------------------------------------------------------- lancador


@dataclass
class _Child:
    role: str
    process: subprocess.Popen
    log: Any  # arquivo temporario com stdout+stderr

    def output(self) -> str:
        try:
            self.log.flush()
            self.log.seek(0)
            return self.log.read().decode("utf-8", errors="replace")
        except (OSError, ValueError):
            return ""


@dataclass
class LaunchState:
    udid: str | None = None
    bundle_id: str | None = None
    tool: str | None = None
    phase: str = "stopped"  # stopped | starting | running | failed
    error: str | None = None
    children: list[_Child] = field(default_factory=list)
    signature: dict[str, Any] | None = None


Progress = Callable[[str, float | None], None]


class WDALauncher:
    """Sobe e derruba o WDA ja instalado num iPhone fisico."""

    def __init__(
        self,
        *,
        state_path: Callable[[], Path],
        commands_factory: Callable[[], Any] = default_commands,
        popen: Callable[..., subprocess.Popen] = subprocess.Popen,
        http_ok: Callable[[str], bool] | None = None,
        clock: Callable[[], float] = time.monotonic,
        sleep: Callable[[float], None] | None = None,
        now: Callable[[], dt.datetime] | None = None,
        wda_port: int = WDA_PORT,
        mjpeg_port: int = MJPEG_PORT,
    ) -> None:
        self._commands_factory = commands_factory
        self._popen = popen
        self._http_ok = http_ok or _http_ok
        self._clock = clock
        self._stop_event = threading.Event()
        self._sleep = sleep or (lambda s: self._stop_event.wait(s))
        self.signatures = SignatureStore(state_path, now=now)
        self.wda_port = wda_port
        self.mjpeg_port = mjpeg_port
        self._lock = threading.RLock()
        self._state = LaunchState()
        self._cancelled: Callable[[], bool] = lambda: False

    # ------------------------------------------------------------- consultas

    @property
    def status_url(self) -> str:
        return f"http://127.0.0.1:{self.wda_port}/status"

    def is_running(self) -> bool:
        with self._lock:
            essenciais = [c for c in self._state.children if c.role != "tunnel"]
            # Lista vazia nao e "rodando": `all([])` e verdadeiro.
            return self._state.phase == "running" and bool(essenciais) and all(
                c.process.poll() is None for c in essenciais)

    def status(self, udid: str | None = None) -> dict[str, Any]:
        """Estado barato, sem tocar no aparelho (fila `query`)."""
        with self._lock:
            estado = self._state
            fase = estado.phase
            if fase == "running" and not self.is_running():
                fase = "failed"
                estado.error = estado.error or "Um dos processos do WDA no iPhone terminou."
            info: dict[str, Any] = {
                "launcher_phase": fase,
                "launcher_udid": estado.udid,
                "launcher_bundle_id": estado.bundle_id,
                "launcher_tool": estado.tool,
                "launcher_error": estado.error,
            }
            alvo = udid or estado.udid
            assinatura = estado.signature if (estado.signature and alvo == estado.udid) else None
        if assinatura is None and alvo:
            assinatura = self.signatures.latest_for(alvo)
        info.update(assinatura or {"signature_days_left": None, "signature_expires_at": None,
                                   "signature_source": None, "signature_warning": False})
        return info

    # ------------------------------------------------------------------ start

    def start(
        self,
        udid: str,
        *,
        bundle_id: str | None = None,
        enable_developer_mode: bool = False,
        timeout_s: float = START_TIMEOUT_S,
        progress: Progress | None = None,
        cancelled: Callable[[], bool] | None = None,
    ) -> dict[str, Any]:
        udid = validate_device_id(udid)
        if bundle_id is not None and not valid_bundle_id(bundle_id):
            raise InvalidInputError(f"bundle_id invalido: {bundle_id!r}")
        progress = progress or (lambda _m, _p=None: None)
        cancelled = cancelled or (lambda: False)
        with self._lock:
            if self.is_running() and self._state.udid == udid and (
                    bundle_id is None or bundle_id == self._state.bundle_id):
                return self._result("WebDriverAgent ja estava respondendo no iPhone.")
        # Fora do lock: a parada leva segundos e o `status` nao pode esperar.
        self._stop_children()
        with self._lock:
            self._stop_event.clear()
            self._state = LaunchState(udid=udid, phase="starting")
        try:
            return self._start(udid, bundle_id, enable_developer_mode, timeout_s, progress, cancelled)
        except RequestCancelledError:
            self.stop()
            raise
        except Exception as exc:
            # Qualquer falha (inclusive OSError de um Popen) derruba o que ja
            # subiu: nada de filho orfao nem fase presa em "starting".
            self._stop_children()
            erro = exc if isinstance(exc, EngineError) else EngineError(
                "Falha ao lançar o WebDriverAgent no iPhone.", detail=f"{type(exc).__name__}: {exc}")
            with self._lock:
                self._state.phase = "failed"
                self._state.error = str(erro)
            if erro is exc:
                raise
            raise erro from exc

    def _check(self, cancelled: Callable[[], bool]) -> None:
        if cancelled() or self._stop_event.is_set():
            raise RequestCancelledError()

    def _start(self, udid, bundle_id, enable_dev, timeout_s, progress, cancelled) -> dict[str, Any]:
        cmds = self._commands_factory()
        self._cancelled = cancelled
        with self._lock:
            self._state.tool = cmds.name

        # 1. Modo de desenvolvedor.
        self._check(cancelled)
        progress("Conferindo o Modo de desenvolvedor do iPhone", 5)
        self._ensure_dev_mode(cmds, udid, enable_dev)

        # 2. Imagem de desenvolvedor (DDI). Ja montada sai com 0.
        self._check(cancelled)
        progress("Montando a imagem de desenvolvedor do iPhone (na primeira vez ela é baixada)", 15)
        mount = self._exec(cmds.mount_ddi(udid), cmds, udid, timeout=MOUNT_TIMEOUT_S)
        if mount.returncode != 0:
            raise self._error(mount.stdout + mount.stderr, "Falha ao montar a imagem de desenvolvedor.")

        # 3. Runner instalado.
        self._check(cancelled)
        if not bundle_id:
            progress("Procurando o WebDriverAgent instalado no iPhone", 30)
            apps = self._exec(cmds.list_apps(udid), cmds, udid)
            if apps.returncode != 0:
                raise self._error(apps.stdout + apps.stderr, "Falha ao listar os apps do iPhone.")
            candidatos = find_runner_bundle(apps.stdout)
            if not candidatos:
                raise EngineError(MSG_NO_WDA)
            bundle_id = candidatos[0]
        with self._lock:
            self._state.bundle_id = bundle_id

        # Validade real da assinatura, se a ferramenta souber dizer.
        real_expiry = self._real_expiry(cmds, udid, bundle_id)

        # 4. Tunel (so go-ios no iOS 17.4+), runner e repasses.
        self._check(cancelled)
        tunel = cmds.tunnel(udid)
        if tunel:
            self._spawn("tunnel", tunel, cmds, udid)
        progress(f"Lançando o WebDriverAgent ({bundle_id})", 45)
        runner = self._spawn("runner", cmds.launch(udid, bundle_id), cmds, udid)
        progress("Repassando as portas do WDA para este computador", 55)
        forwards = [
            self._spawn(f"forward:{self.wda_port}", cmds.forward(udid, self.wda_port, WDA_PORT), cmds, udid),
            self._spawn(f"forward:{self.mjpeg_port}", cmds.forward(udid, self.mjpeg_port, MJPEG_PORT), cmds, udid),
        ]

        # 5. Espera o /status.
        progress("Esperando o WebDriverAgent responder", 65)
        limite = self._clock() + timeout_s
        while True:
            self._check(cancelled)
            if runner.process.poll() is not None:
                saida = runner.output()
                if "expired" in saida.lower() or "code signature" in saida.lower():
                    self.signatures.forget(udid, bundle_id)
                raise self._error(saida, "O WebDriverAgent fechou logo depois de lançado.")
            for fw in forwards:
                if fw.process.poll() is not None:
                    porta = int(fw.role.split(":")[1])
                    raise self._error(fw.output(), f"O repasse da porta {porta} parou.", port=porta)
            if self._http_ok(self.status_url):
                break
            if self._clock() >= limite:
                raise EngineError(MSG_TIMEOUT.format(s=int(timeout_s)), detail=_tail(runner.output()))
            self._sleep(POLL_S)

        assinatura = self.signatures.record_success(udid, bundle_id, real_expiry)
        with self._lock:
            # Um `stop()` pode ter rodado durante o registro acima: decidido sob
            # o mesmo lock, para nunca marcar "running" sem filhos.
            if self._stop_event.is_set() or cancelled() or not self._state.children:
                raise RequestCancelledError()
            self._state.phase = "running"
            self._state.error = None
            self._state.signature = assinatura
        progress("WebDriverAgent no ar no iPhone", 100)
        return self._result("WebDriverAgent no ar no iPhone.")

    def _result(self, message: str) -> dict[str, Any]:
        with self._lock:
            estado = self._state
            base = {"udid": estado.udid, "bundle_id": estado.bundle_id, "tool": estado.tool,
                    "message": message, "wda_running": True, "mode": "device"}
            assinatura = estado.signature
        base.update(assinatura or self.signatures.latest_for(base["udid"]) or {})
        return base

    def _ensure_dev_mode(self, cmds, udid: str, enable: bool) -> None:
        cmd = cmds.dev_mode_status(udid)
        if cmd is None:
            return
        res = self._exec(cmd, cmds, udid)
        if res.returncode != 0:
            mensagem = friendly_error(res.stdout + res.stderr)
            if mensagem in (MSG_LOCKED, MSG_NOT_PAIRED, MSG_NOT_CONNECTED):
                raise EngineError(mensagem, detail=_tail(res.stderr))
            # iOS 15 e anteriores nao tem o modo: segue e deixa a montagem dizer.
            logger.info("Estado do Modo de desenvolvedor indisponivel: %s", _tail(res.stderr, 200))
            return
        if parse_bool(res.stdout) is not False:
            return
        if not enable:
            self._reveal(cmds, udid)
            raise EngineError(MSG_DEV_MODE_OFF)
        ligar = self._exec(cmds.enable_dev_mode(udid), cmds, udid, timeout=MOUNT_TIMEOUT_S)
        if ligar.returncode != 0:
            self._reveal(cmds, udid)
            raise self._error(ligar.stdout + ligar.stderr, MSG_DEV_MODE_OFF)

    def _reveal(self, cmds, udid: str) -> None:
        cmd = cmds.reveal_dev_mode(udid)
        if cmd is None:
            return
        with contextlib.suppress(EngineError):
            self._exec(cmd, cmds, udid)

    def _real_expiry(self, cmds, udid: str, bundle_id: str) -> dt.datetime | None:
        cmd = cmds.list_profiles(udid)
        if cmd is None:
            return None
        try:
            res = self._exec(cmd, cmds, udid)
        except EngineError:
            return None
        if res.returncode != 0:
            return None
        return profile_expiration(res.stdout, bundle_id)

    @staticmethod
    def _error(output: str, fallback: str, *, port: int | None = None) -> EngineError:
        return EngineError(friendly_error(output, port=port) or fallback, detail=_tail(output) or None)

    # -------------------------------------------------------------- processos

    def _exec(self, cmd: list[str], cmds, udid: str, timeout: float = QUICK_TIMEOUT_S):
        """Comando curto, mas interrompivel: a montagem da DDI leva minutos.

        Popen em grupo proprio e espera em fatias; `stop()` ou cancelamento
        encerram o grupo pela escada do `compat` e levantam o cancelamento.
        """
        with tempfile.TemporaryFile(prefix="mobaile-wda-out-") as out, \
                tempfile.TemporaryFile(prefix="mobaile-wda-err-") as err:
            try:
                process = self._popen(cmd, stdin=subprocess.DEVNULL, stdout=out, stderr=err,
                                      env=cmds.env(udid), **compat.new_process_group_kwargs())
            except FileNotFoundError as exc:
                raise ToolNotFoundError(MSG_NO_TOOL, detail=INSTALL_HINT) from exc
            except OSError as exc:
                raise EngineError(f"Nao consegui rodar {' '.join(cmd[3:5])}: {exc}") from exc
            compat.track_process_group(process)
            filho = _Child("exec", process, out)
            limite = self._clock() + timeout
            while process.poll() is None:
                if self._cancelled() or self._stop_event.is_set():
                    self._terminate([filho])
                    raise RequestCancelledError()
                if self._clock() >= limite:
                    self._terminate([filho])
                    raise EngineError(f"O comando {' '.join(cmd[3:5])} nao respondeu em {int(timeout)} s.")
                self._stop_event.wait(0.1)

            def ler(arquivo) -> str:
                arquivo.flush()
                arquivo.seek(0)
                return arquivo.read().decode("utf-8", errors="replace")

            return subprocess.CompletedProcess(cmd, process.returncode, ler(out), ler(err))

    def _spawn(self, role: str, cmd: list[str], cmds, udid: str) -> _Child:
        # Vive enquanto o filho vive; fechado em `_stop_children`.
        log = tempfile.TemporaryFile(prefix="mobaile-wda-")  # noqa: SIM115
        try:
            process = self._popen(
                cmd, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT,
                env=cmds.env(udid), **compat.new_process_group_kwargs(),
            )
        except BaseException as exc:
            log.close()
            if isinstance(exc, FileNotFoundError):
                raise ToolNotFoundError(MSG_NO_TOOL, detail=INSTALL_HINT) from exc
            raise
        filho = _Child(role, process, log)
        with self._lock:
            # Registrado antes de qualquer outro passo: se algo falhar daqui em
            # diante, `_stop_children` alcanca este filho.
            self._state.children.append(filho)
        compat.track_process_group(process)
        return filho

    # ------------------------------------------------------------------- stop

    def stop(self) -> dict[str, Any]:
        """Encerra runner e repasses. Idempotente."""
        self._stop_event.set()
        parados = self._stop_children()
        with self._lock:
            self._state.phase = "stopped"
            self._state.signature = None
        return {"stopped": True, "processes": parados}

    def _stop_children(self) -> int:
        with self._lock:
            filhos = list(self._state.children)
            self._state.children = []
        self._terminate(filhos)
        for filho in filhos:
            with contextlib.suppress(OSError, ValueError):
                filho.log.close()
        return len(filhos)

    @staticmethod
    def _terminate(filhos: list[_Child]) -> None:
        vivos = [f for f in filhos if compat.group_alive(f.process)]
        # Todos os degraus em paralelo: o tempo total e o de um processo so.
        for degrau, prazo in compat.STOP_LADDER:
            vivos = [f for f in vivos if compat.group_alive(f.process)]
            if not vivos:
                break
            for filho in vivos:
                try:
                    compat.signal_process_group(filho.process, degrau)
                except (ProcessLookupError, PermissionError, OSError) as exc:
                    logger.debug("Sinal %s no %s: %s", degrau, filho.role, exc)
            limite = time.monotonic() + prazo
            while time.monotonic() < limite and any(compat.group_alive(f.process) for f in vivos):
                time.sleep(0.05)


def _http_ok(url: str) -> bool:
    import requests

    try:
        return requests.get(url, timeout=2).status_code == 200
    except requests.RequestException:
        return False
