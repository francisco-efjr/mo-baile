import io
import json
import logging
import re
import shutil
import subprocess
import time

from PIL import Image

from mobaile.adapters.ios_wda_launcher import is_physical_udid
from mobaile.config import settings
from mobaile.domain.errors import InvalidInputError, ToolNotFoundError
from mobaile.security import validate_device_id

logger = logging.getLogger(__name__)


class IOSBridge:
    # `requests` e importado dentro de cada metodo que fala com o WDA: no topo do
    # modulo ele pesava na subida de todo motor, inclusive de quem so usa Android.

    def __init__(self, wda_url: str | None = None):
        self.wda_url = wda_url or settings.wda_url
        self.session_id: str | None = None
        # Sem I/O no construtor. A versao anterior abria sessao aqui, o que
        # travava a criacao do objeto por ate 6 s quando o WDA_URL apontava para
        # um host que engole pacotes. A sessao passa a ser criada no primeiro uso.

    def _ensure_session(self) -> str | None:
        import requests

        if self.session_id:
            return self.session_id

        try:
            res = requests.get(f"{self.wda_url}/status", timeout=2)
            if res.status_code == 200:
                sid = res.json().get("sessionId")
                if sid:
                    self.session_id = sid
                    return self.session_id
        except Exception:
            pass

        try:
            res = requests.post(f"{self.wda_url}/session", json={"capabilities": {}}, timeout=4)
            if res.status_code == 200:
                data = res.json()
                sid = data.get("sessionId") or (data.get("value") or {}).get("sessionId")
                if sid:
                    self.session_id = sid
                    return self.session_id
        except Exception:
            pass

        return None

    def set_mjpeg_scaling(self, percent: int, quality: int = 80) -> bool:
        """Pede ao WDA quadros MJPEG reduzidos (`mjpegScalingFactor`, em %).

        Sem isso o fluxo vem em pixels nativos e cada quadro teria de ser
        decodificado, reduzido e reencodado no motor. Melhor esforco: WDA
        antigo sem a configuracao devolve erro e o motor segue.
        """
        import requests

        sid = self._ensure_session()
        if not sid:
            return False
        try:
            res = requests.post(
                f"{self.wda_url}/session/{sid}/appium/settings",
                json={"settings": {"mjpegScalingFactor": max(1, min(100, int(percent))),
                                   "mjpegServerScreenshotQuality": max(1, min(100, int(quality)))}},
                timeout=4,
            )
            return res.status_code == 200
        except Exception:
            return False

    def list_booted_simulators(self) -> list[tuple[str, str]]:
        try:
            cmd = ["xcrun", "simctl", "list", "devices"]
            proc = subprocess.run(cmd, capture_output=True, timeout=5)
            if proc.returncode != 0:
                return []

            output = proc.stdout.decode("utf-8", errors="ignore")
            booted_devices: list[tuple[str, str]] = []
            pattern = re.compile(r"^\s*(.*?)\s*\(([A-F0-9\-]+)\)\s*\(Booted\)", re.IGNORECASE)

            for line in output.splitlines():
                match = pattern.match(line)
                if match:
                    booted_devices.append((match.group(2).strip(), match.group(1).strip()))

            return booted_devices
        except Exception:
            return []

    def take_screenshot(self, device_udid: str = "booted", fmt: str = "png") -> Image.Image | None:
        """Print do simulador. `fmt="jpeg"` so no espelho (PERF-3, K3): decodifica
        em ~4 ms contra ~16 ms do PNG; o inspetor continua em PNG.

        iPhone fisico nao tem `simctl`: o print vem do proprio WDA
        (`GET /screenshot`, PNG em base64), em pixels nativos como o do simulador.
        """
        if is_physical_udid(device_udid):
            return self.wda_screenshot()
        try:
            cmd = ["xcrun", "simctl", "io", device_udid, "screenshot"]
            if fmt == "jpeg":
                cmd.append("--type=jpeg")
            cmd.append("-")
            proc = subprocess.run(cmd, capture_output=True, timeout=6)
            if proc.returncode == 0 and proc.stdout:
                img = Image.open(io.BytesIO(proc.stdout)).convert("RGB")
                img.load()
                return img
        except Exception:
            pass
        return None

    def wda_screenshot(self) -> Image.Image | None:
        """Print pelo WDA, que serve para simulador e aparelho."""
        import base64

        import requests

        try:
            res = requests.get(f"{self.wda_url}/screenshot", timeout=10)
            if res.status_code != 200:
                return None
            valor = res.json().get("value")
            if not isinstance(valor, str) or not valor:
                return None
            img = Image.open(io.BytesIO(base64.b64decode(valor))).convert("RGB")
            img.load()
            return img
        except Exception:
            return None

    def window_size(self) -> tuple[int, int] | None:
        """Tamanho da tela em pontos, o espaco de coordenadas do toque no WDA."""
        import requests

        try:
            res = requests.get(f"{self.wda_url}/window/size", timeout=4)
            valor = res.json().get("value") or {}
            largura, altura = int(valor.get("width", 0)), int(valor.get("height", 0))
        except Exception:
            return None
        return (largura, altura) if largura > 0 and altura > 0 else None

    # Aparelho por cabo: listar abre um processo filho do pymobiledevice3, que
    # leva perto de um segundo. O vigia pergunta a cada poucos segundos.
    PHYSICAL_TTL_S = 5.0

    def list_physical_devices(self, *, max_age: float | None = None) -> list[dict]:
        """iPhones/iPads conectados por cabo (lista vazia sem pymobiledevice3).

        Reusa `ios_device_log.list_devices`, que roda no processo filho. Falha
        vira lista vazia com log: o vigia nao pode cair porque o usbmuxd sumiu.
        """
        from mobaile.adapters import ios_device_log

        idade = self.PHYSICAL_TTL_S if max_age is None else max_age
        cache = getattr(self, "_physical_cache", None)
        agora = time.monotonic()
        if cache is not None and agora - cache[0] < idade:
            return list(cache[1])
        if not ios_device_log.is_available():
            return []
        try:
            devices = ios_device_log.list_devices()
        except Exception as exc:
            logger.info("Nao consegui listar iPhones por cabo: %s", exc)
            devices = []
        self._physical_cache = (agora, list(devices))
        return list(devices)

    def get_ui_hierarchy(self) -> str | None:
        import requests

        try:
            res = requests.get(f"{self.wda_url}/source", timeout=6)
            if res.status_code == 200:
                data = res.json()
                xml_val = data.get("value")
                if isinstance(xml_val, str) and "XCUIElementType" in xml_val:
                    return xml_val
        except Exception:
            pass
        return None

    @staticmethod
    def _sessao_invalida(res) -> bool:
        """O WDA disse que o id de sessao em cache nao existe mais.

        Um 404 sozinho nao basta: no W3C ele tambem e "unknown command" e "no
        such element". Tratar qualquer 404 como sessao caduca pulava o
        fallback `/actions` de um WDA sem a rota `/wda/tap`.
        """
        if res.status_code != 404:
            return False
        try:
            erro = ((res.json() or {}).get("value") or {}).get("error", "")
        except (ValueError, AttributeError):
            erro = ""
        return "invalid session" in str(erro).lower()

    def tap(self, x: int, y: int) -> bool:
        """Toca em (x, y). Se o id de sessao caducou, abre outro e tenta uma vez.

        O 404 do WDA e uma resposta HTTP, nao excecao: antes o id velho ficava
        em cache e todo toque falhava ate reiniciar o motor. So o 404 refaz; um
        500 nao e id caduco, e repetir poderia tocar duas vezes.
        """
        for _tentativa in range(2):
            sid = self._ensure_session()
            if not sid:
                return False
            resultado = self._tap_na_sessao(sid, x, y)
            if resultado is not None:
                return resultado
            if self.session_id == sid:
                self.session_id = None
        return False

    def _tap_na_sessao(self, sid: str, x: int, y: int) -> bool | None:
        """`True`/`False` pelo resultado, `None` se a sessao `sid` caducou."""
        import requests

        try:
            res = requests.post(
                f"{self.wda_url}/session/{sid}/wda/tap",
                json={"x": x, "y": y},
                timeout=4,
            )
            if res.status_code == 200:
                return True
            if self._sessao_invalida(res):
                return None
        except Exception:
            pass

        try:
            action_payload = {
                "actions": [
                    {
                        "type": "pointer",
                        "id": "finger1",
                        "parameters": {"pointerType": "touch"},
                        "actions": [
                            {"type": "pointerMove", "duration": 0, "x": x, "y": y},
                            {"type": "pointerDown", "button": 0},
                            {"type": "pause", "duration": 60},
                            {"type": "pointerUp", "button": 0},
                        ],
                    }
                ]
            }
            res = requests.post(
                f"{self.wda_url}/session/{sid}/actions",
                json=action_payload,
                timeout=4,
            )
            if self._sessao_invalida(res):
                return None
            return res.status_code == 200
        except Exception:
            self.session_id = None
            return False

    # ------------------------------------------------------- ciclo do simulador

    def list_all_simulators(self) -> list[dict]:
        """Todos os simuladores instalados, ligados ou nao.

        `list_booted_simulators` so enxerga os que ja estao de pe, o que basta
        para espelhar mas nao para oferecer "abrir simulador" na interface.
        """
        try:
            proc = subprocess.run(
                ["xcrun", "simctl", "list", "devices", "--json"],
                capture_output=True, timeout=15, check=False,
            )
            if proc.returncode != 0:
                logger.warning("simctl list falhou: %s", proc.stderr.decode(errors="ignore")[:200])
                return []
            data = json.loads(proc.stdout.decode("utf-8", errors="ignore"))
        except FileNotFoundError:
            raise ToolNotFoundError("xcrun nao encontrado. Instale as Command Line Tools do Xcode.") from None
        except (subprocess.TimeoutExpired, json.JSONDecodeError, OSError) as exc:
            logger.warning("Nao foi possivel listar simuladores: %s", exc)
            return []

        simuladores: list[dict] = []
        for runtime, devices in (data.get("devices") or {}).items():
            # "com.apple.CoreSimulator.SimRuntime.iOS-18-0" -> "iOS 18.0"
            rotulo = runtime.rsplit(".", 1)[-1].replace("iOS-", "iOS ").replace("-", ".")
            for device in devices:
                if not device.get("isAvailable", True):
                    continue
                simuladores.append({
                    "udid": device.get("udid", ""),
                    "name": device.get("name", ""),
                    "state": device.get("state", "Shutdown"),
                    "runtime": rotulo,
                    "booted": device.get("state") == "Booted",
                })
        # Ligados primeiro, depois por nome: e a ordem util num menu.
        simuladores.sort(key=lambda s: (not s["booted"], s["name"]))
        return simuladores

    def boot_simulator(self, udid: str, open_app: bool = True) -> tuple[bool, str]:
        """Liga o simulador e traz a janela do Simulator para a frente.

        Devolve `(ok, mensagem)`. Simulador ja ligado conta como sucesso: o
        usuario pediu "abre isso", e ele esta aberto.
        """
        udid = validate_device_id(udid)
        try:
            proc = subprocess.run(
                ["xcrun", "simctl", "boot", udid],
                capture_output=True, timeout=90, check=False,
            )
            erro = proc.stderr.decode("utf-8", errors="ignore").strip()
            ja_ligado = "current state: Booted" in erro or "Booted" in erro

            if proc.returncode != 0 and not ja_ligado:
                return False, erro or "simctl boot falhou sem mensagem."

            if open_app:
                # `simctl boot` sobe o runtime, mas nao mostra a janela.
                subprocess.run(["open", "-a", "Simulator"], capture_output=True, timeout=20, check=False)

            return True, "Simulador ja estava ligado." if ja_ligado else "Simulador iniciado."
        except FileNotFoundError:
            raise ToolNotFoundError("xcrun nao encontrado. Instale as Command Line Tools do Xcode.") from None
        except subprocess.TimeoutExpired:
            return False, "O simulador demorou demais para iniciar."
        except OSError as exc:
            return False, str(exc)

    def shutdown_simulator(self, udid: str) -> bool:
        try:
            proc = subprocess.run(
                ["xcrun", "simctl", "shutdown", validate_device_id(udid)],
                capture_output=True, timeout=30, check=False,
            )
            return proc.returncode == 0
        except (OSError, subprocess.TimeoutExpired, InvalidInputError) as exc:
            logger.warning("Nao foi possivel desligar o simulador: %s", exc)
            return False

    def is_wda_running(self) -> bool:
        """Checagem barata de disponibilidade do WebDriverAgent."""
        import requests

        try:
            return requests.get(f"{self.wda_url}/status", timeout=2).status_code == 200
        except requests.RequestException:
            return False

    @staticmethod
    def is_xcrun_available() -> bool:
        return shutil.which("xcrun") is not None
