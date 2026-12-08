"""WDA num iPhone fisico sem Mac (ADR 0010): lancador, validade da assinatura,
roteamento no servidor e print pelo WDA.

Sem iPhone conectado: as ferramentas (pymobiledevice3, go-ios) sao trocadas por
falsos que respondem como as linhas de comando reais.
"""

from __future__ import annotations

import base64
import datetime as dt
import io
import json
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import MagicMock, patch

from PIL import Image

from mobaile import compat
from mobaile.adapters import ios_wda_launcher as L
from mobaile.adapters.ios_wda import IOSBridge
from mobaile.domain.errors import EngineError, RequestCancelledError
from mobaile.services.devices import DeviceWatcher

UDID = "00008030-001A2C3E0A88802E"
BUNDLE = "com.facebook.WebDriverAgentRunner.xctrunner"
AGORA = dt.datetime(2026, 12, 8, 12, 0, tzinfo=dt.timezone.utc)


class FakeProc:
    _seq = 1000

    def __init__(self, cmd, alive=True, output=b""):
        FakeProc._seq += 1
        self.pid = FakeProc._seq
        self.cmd = cmd
        self.returncode = None if alive else 1
        self.output = output

    def poll(self):
        return self.returncode


class FakeTools:
    """Responde como `python -m pymobiledevice3 ...` (pelos argumentos)."""

    def __init__(self, *, dev_mode="true", apps=None, profiles=None, mount_rc=0, runner_dies=None,
                 status_after=1, enable_rc=0):
        self.dev_mode = dev_mode
        self.apps = apps if apps is not None else {BUNDLE: {"CFBundleName": "WebDriverAgentRunner-Runner"}}
        self.profiles = profiles if profiles is not None else []
        self.mount_rc = mount_rc
        self.enable_rc = enable_rc
        self.runner_dies = runner_dies
        self.status_after = status_after
        self.calls: list[list[str]] = []
        self.spawned: list[FakeProc] = []
        self.http_calls = 0

    @staticmethod
    def _cp(rc=0, out="", err=""):
        return subprocess.CompletedProcess([], rc, out, err)

    def run(self, cmd, **kwargs):
        assert kwargs["stdin"] is subprocess.DEVNULL
        self.calls.append(cmd)
        sub = " ".join(cmd[3:5])
        if sub == "amfi developer-mode-status":
            return self._cp(out=self.dev_mode + "\n")
        if sub == "amfi enable-developer-mode":
            err = "" if self.enable_rc == 0 else "ERROR Cannot enable Developer Mode while the device has a passcode set."
            return self._cp(self.enable_rc, err=err)
        if sub == "amfi reveal-developer-mode":
            return self._cp()
        if sub == "mounter auto-mount":
            err = "" if self.mount_rc == 0 else "ERROR Developer Mode is disabled. You can try to enable it"
            return self._cp(self.mount_rc, err=err)
        if sub == "apps list":
            return self._cp(out=json.dumps(self.apps))
        if sub == "provision list":
            return self._cp(out=json.dumps(self.profiles))
        raise AssertionError(f"comando inesperado: {cmd}")

    LONG_LIVED = ("xcuitest", "forward", "tunnel")

    def popen(self, cmd, **kwargs):
        assert kwargs["stdin"] is subprocess.DEVNULL
        if not any(p in cmd for p in self.LONG_LIVED):
            # Comando curto: termina na hora, com a saida nos arquivos.
            cp = self.run(cmd, stdin=kwargs["stdin"])
            kwargs["stdout"].write((cp.stdout or "").encode())
            kwargs["stderr"].write((cp.stderr or "").encode())
            proc = FakeProc(cmd)
            proc.returncode = cp.returncode
            return proc
        proc = FakeProc(cmd)
        if self.runner_dies and "xcuitest" in cmd:
            proc.returncode = 1
            kwargs["stdout"].write(self.runner_dies.encode())
        self.spawned.append(proc)
        return proc

    def http_ok(self, _url):
        self.http_calls += 1
        return self.http_calls >= self.status_after


class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.state = Path(self.tmp.name) / L.STATE_FILE
        # Grupo de processo falso: `signal_process_group` "mata" o FakeProc.
        def sinal(proc, _degrau):
            proc.returncode = -1
        for nome, valor in (("group_alive", lambda p: p.poll() is None),
                            ("signal_process_group", sinal),
                            ("track_process_group", lambda p: None),
                            ("new_process_group_kwargs", lambda: {})):
            patcher = patch.object(compat, nome, valor)
            patcher.start()
            self.addCleanup(patcher.stop)

    def launcher(self, tools, *, clock=None, now=AGORA):
        relogio = clock or (lambda: 0.0)
        return L.WDALauncher(
            state_path=lambda: self.state,
            commands_factory=lambda: L.Pmd3Commands(python="py"),
            popen=tools.popen, http_ok=tools.http_ok,
            clock=relogio, sleep=lambda _s: None, now=lambda: now,
        )


class TestComandos(unittest.TestCase):
    def test_pymobiledevice3_usa_o_python_do_motor_e_a_sintaxe_atual(self):
        c = L.Pmd3Commands(python="py")
        self.assertEqual(c.dev_mode_status(UDID), ["py", "-m", "pymobiledevice3", "amfi", "developer-mode-status",
                                                   "--udid", UDID])
        self.assertEqual(c.mount_ddi(UDID)[3:5], ["mounter", "auto-mount"])
        self.assertEqual(c.launch(UDID, BUNDLE),
                         ["py", "-m", "pymobiledevice3", "developer", "dvt", "xcuitest", "--udid", UDID, "--",
                          BUNDLE])
        self.assertEqual(c.forward(UDID, 8100, 8100),
                         ["py", "-m", "pymobiledevice3", "usbmux", "forward", "8100", "8100", "--udid", UDID])
        self.assertIsNone(c.tunnel(UDID))
        env = c.env(UDID)
        self.assertEqual(env["PYMOBILEDEVICE3_UDID"], UDID)
        self.assertEqual(env["NO_COLOR"], "1")

    def test_go_ios_plano_b(self):
        c = L.GoIOSCommands("ios.exe")
        self.assertEqual(c.launch(UDID, BUNDLE), [
            "ios.exe", "runwda", f"--bundleid={BUNDLE}", f"--testrunnerbundleid={BUNDLE}",
            "--xctestconfig=WebDriverAgentRunner.xctest", f"--udid={UDID}"])
        self.assertEqual(c.forward(UDID, 9100, 9100), ["ios.exe", "forward", "9100", "9100", f"--udid={UDID}"])
        self.assertEqual(c.mount_ddi(UDID), ["ios.exe", "image", "auto", f"--udid={UDID}"])
        self.assertEqual(c.tunnel(UDID), ["ios.exe", "tunnel", "start", "--userspace"])

    def test_sem_ferramenta_nenhuma_explica_como_instalar(self):
        with patch.object(L, "pymobiledevice3_available", return_value=False), \
             patch.object(L, "find_go_ios", return_value=None), self.assertRaises(EngineError) as ctx:
            L.default_commands()
        self.assertIn("pymobiledevice3", str(ctx.exception))


class TestLeituraDeSaida(unittest.TestCase):
    def test_udid_fisico_contra_simulador(self):
        self.assertTrue(L.is_physical_udid(UDID))
        self.assertTrue(L.is_physical_udid(UDID.replace("-", "")))  # o Windows tira o hifen
        self.assertTrue(L.is_physical_udid("a" * 40))
        self.assertFalse(L.is_physical_udid("6F1B2C3D-1111-2222-3333-444455556666"))
        self.assertFalse(L.is_physical_udid("booted"))
        self.assertFalse(L.is_physical_udid(None))

    def test_runner_pelo_sufixo_e_pelo_nome(self):
        apps = {"br.app": {}, "com.x.WebDriverAgentRunner.xctrunner": {}, "com.outro.xctrunner": {},
                "com.sideloadly.abc": {"CFBundleName": "WebDriverAgentRunner-Runner"}}
        achados = L.find_runner_bundle(json.dumps(apps))
        self.assertEqual(achados[0], "com.x.WebDriverAgentRunner.xctrunner")
        self.assertIn("com.outro.xctrunner", achados)
        self.assertIn("com.sideloadly.abc", achados)
        self.assertNotIn("br.app", achados)

    def test_runner_na_lista_do_go_ios_e_em_texto(self):
        lista = json.dumps([{"CFBundleIdentifier": BUNDLE}, {"CFBundleIdentifier": "br.app"}])
        self.assertEqual(L.find_runner_bundle(lista), [BUNDLE])
        self.assertEqual(L.find_runner_bundle(f"log\n{BUNDLE} 1.0\n"), [BUNDLE])
        self.assertEqual(L.find_runner_bundle("{}"), [])

    def test_validade_real_pelo_perfil(self):
        perfis = [
            {"Entitlements": {"application-identifier": "TEAM.*"}, "ExpirationDate": "2026-12-20T00:00:00"},
            {"Entitlements": {"application-identifier": f"TEAM.{BUNDLE}"}, "ExpirationDate": "2026-12-12T10:00:00"},
            {"Entitlements": {"application-identifier": "TEAM.br.outro"}, "ExpirationDate": "2027-01-01T00:00:00"},
        ]
        expira = L.profile_expiration(json.dumps(perfis), BUNDLE)
        self.assertEqual(expira, dt.datetime(2026, 12, 12, 10, tzinfo=dt.timezone.utc))
        self.assertEqual(L.profile_expiration(json.dumps(perfis[:1]), BUNDLE),
                         dt.datetime(2026, 12, 20, tzinfo=dt.timezone.utc))
        self.assertIsNone(L.profile_expiration(json.dumps(perfis[2:]), BUNDLE))
        self.assertIsNone(L.profile_expiration("nada", BUNDLE))

    def test_erros_conhecidos_viram_mensagem_amigavel(self):
        casos = {
            "AppNotInstalledError: The test runner app is not installed on the device: x": L.MSG_NO_WDA,
            "Developer Mode is disabled. You can try to enable it": L.MSG_DEV_MODE_OFF,
            "Device is password protected. Please unlock and retry.": L.MSG_LOCKED,
            "Device is not paired.": L.MSG_NOT_PAIRED,
            "The provisioning profile has expired": L.MSG_EXPIRED,
            "it has an invalid code signature, inadequate entitlements": L.MSG_EXPIRED,
            "its profile has not been explicitly trusted by the user": L.MSG_UNTRUSTED,
        }
        for saida, esperado in casos.items():
            with self.subTest(saida=saida):
                self.assertEqual(L.friendly_error(saida), esperado)
        self.assertIn("8100", L.friendly_error("OSError: [Errno 10048] only one usage of each socket address", port=8100))
        self.assertIn("Modo de desenvolvedor", L.friendly_error("device has a passcode set"))
        self.assertIsNone(L.friendly_error("algo novo"))


class TestMaquinaDeEstados(Base):
    def test_sucesso_lanca_runner_e_repasses_e_registra_a_validade(self):
        tools = FakeTools(status_after=3)
        fases = []
        res = self.launcher(tools).start(UDID, progress=lambda m, p=None: fases.append(p))
        self.assertTrue(res["wda_running"])
        self.assertEqual(res["bundle_id"], BUNDLE)
        self.assertEqual(res["mode"], "device")
        papeis = [" ".join(p.cmd[3:6]) for p in tools.spawned]
        self.assertEqual(papeis, ["developer dvt xcuitest", "usbmux forward 8100", "usbmux forward 9100"])
        self.assertEqual(fases[-1], 100)
        # Sem perfil: estimativa de 7 dias a partir de agora.
        self.assertEqual(res["signature_days_left"], 7)
        self.assertEqual(res["signature_source"], "estimate_7_days")
        self.assertFalse(res["signature_warning"])
        self.assertTrue(self.state.exists())

    def test_validade_real_do_perfil_vence_a_estimativa(self):
        perfis = [{"Entitlements": {"application-identifier": f"TEAM.{BUNDLE}"},
                   "ExpirationDate": "2026-12-09T18:00:00Z"}]
        res = self.launcher(FakeTools(profiles=perfis)).start(UDID)
        self.assertEqual(res["signature_source"], "provisioning_profile")
        self.assertEqual(res["signature_days_left"], 1)
        self.assertTrue(res["signature_warning"])

    def test_modo_de_desenvolvedor_desligado_mostra_o_caminho(self):
        tools = FakeTools(dev_mode="false")
        launcher = self.launcher(tools)
        with self.assertRaises(EngineError) as ctx:
            launcher.start(UDID)
        self.assertIn("Privacidade e Segurança", str(ctx.exception))
        self.assertIn(["py", "-m", "pymobiledevice3", "amfi", "reveal-developer-mode", "--udid", UDID], tools.calls)
        self.assertEqual(tools.spawned, [])
        self.assertEqual(launcher.status()["launcher_phase"], "failed")

    def test_ligar_modo_com_codigo_de_bloqueio_pede_o_manual(self):
        tools = FakeTools(dev_mode="false", enable_rc=1)
        with self.assertRaises(EngineError) as ctx:
            self.launcher(tools).start(UDID, enable_developer_mode=True)
        self.assertIn("código de bloqueio", str(ctx.exception))

    def test_sem_wda_instalado(self):
        with self.assertRaises(EngineError) as ctx:
            self.launcher(FakeTools(apps={"br.app": {}})).start(UDID)
        self.assertEqual(str(ctx.exception), L.MSG_NO_WDA)

    def test_bundle_informado_pula_a_busca(self):
        tools = FakeTools(apps={})
        res = self.launcher(tools).start(UDID, bundle_id="com.meu.WDA.xctrunner")
        self.assertEqual(res["bundle_id"], "com.meu.WDA.xctrunner")
        self.assertFalse(any(c[3:5] == ["apps", "list"] for c in tools.calls))

    def test_assinatura_vencida_e_esquecida(self):
        launcher = self.launcher(FakeTools())
        launcher.start(UDID)
        launcher.stop()
        tools = FakeTools(runner_dies="ERROR ... invalid code signature, inadequate entitlements")
        launcher = self.launcher(tools)
        with self.assertRaises(EngineError) as ctx:
            launcher.start(UDID)
        self.assertEqual(str(ctx.exception), L.MSG_EXPIRED)
        self.assertIsNone(launcher.signatures.latest_for(UDID))
        self.assertTrue(all(p.returncode is not None for p in tools.spawned), "filhos ficaram vivos")

    def test_tempo_esgotado_derruba_os_filhos(self):
        tools = FakeTools(status_after=10**9)
        tempo = iter(range(0, 10_000, 30))
        with self.assertRaises(EngineError) as ctx:
            self.launcher(tools, clock=lambda: float(next(tempo))).start(UDID, timeout_s=60)
        self.assertIn("não respondeu", str(ctx.exception))
        self.assertTrue(all(p.returncode is not None for p in tools.spawned))

    def test_cancelamento_para_tudo(self):
        tools = FakeTools(status_after=10**9)
        chamadas = {"n": 0}

        def cancelado():
            chamadas["n"] += 1
            return chamadas["n"] > 5

        launcher = self.launcher(tools)
        with self.assertRaises(RequestCancelledError):
            launcher.start(UDID, cancelled=cancelado)
        self.assertTrue(tools.spawned)
        self.assertTrue(all(p.returncode is not None for p in tools.spawned))
        self.assertEqual(launcher.status()["launcher_phase"], "stopped")

    def test_stop_e_idempotente(self):
        tools = FakeTools()
        launcher = self.launcher(tools)
        launcher.start(UDID)
        self.assertTrue(launcher.is_running())
        self.assertEqual(launcher.stop(), {"stopped": True, "processes": 3})
        self.assertTrue(all(p.returncode is not None for p in tools.spawned))
        self.assertEqual(launcher.stop(), {"stopped": True, "processes": 0})
        self.assertFalse(launcher.is_running())

    def test_segundo_start_no_mesmo_aparelho_reaproveita(self):
        tools = FakeTools()
        launcher = self.launcher(tools)
        launcher.start(UDID)
        res = launcher.start(UDID)
        self.assertIn("ja estava", res["message"])
        self.assertEqual(len(tools.spawned), 3)


class TestRevisao(Base):
    """Regressoes da revisao independente do lancador."""

    def test_stop_durante_o_registro_nao_deixa_running_sem_filhos(self):
        tools = FakeTools()
        launcher = self.launcher(tools)
        original = launcher.signatures.record_success

        def registrar_e_parar(*args):
            info = original(*args)
            launcher.stop()  # outra thread chamou wda.stop bem aqui
            return info

        launcher.signatures.record_success = registrar_e_parar
        with self.assertRaises(RequestCancelledError):
            launcher.start(UDID)
        self.assertFalse(launcher.is_running())
        self.assertEqual(launcher.status()["launcher_phase"], "stopped")
        # O start seguinte nao pode voltar cedo com "ja estava respondendo".
        launcher.signatures.record_success = original
        self.assertNotIn("ja estava", launcher.start(UDID)["message"])

    def test_running_sem_filhos_nao_e_running(self):
        launcher = self.launcher(FakeTools())
        launcher._state.phase = "running"
        self.assertFalse(launcher.is_running())

    def test_oserror_no_popen_derruba_o_que_subiu_e_fecha_o_log(self):
        tools = FakeTools()
        popen_original = tools.popen
        logs = []

        def popen(cmd, **kwargs):
            if "forward" in cmd and "9100" in cmd:
                logs.append(kwargs["stdout"])
                raise PermissionError("acesso negado")
            return popen_original(cmd, **kwargs)

        tools.popen = popen
        launcher = self.launcher(tools)
        with self.assertRaises(EngineError) as ctx:
            launcher.start(UDID)
        self.assertNotIsInstance(ctx.exception, RequestCancelledError)
        self.assertIn("PermissionError", ctx.exception.detail)
        self.assertTrue(all(p.returncode is not None for p in tools.spawned), "filho anterior ficou vivo")
        self.assertTrue(logs[0].closed)
        self.assertEqual(launcher.status()["launcher_phase"], "failed")

    def test_bundle_id_que_parece_opcao_e_recusado(self):
        tools = FakeTools()
        with self.assertRaises(EngineError) as ctx:
            self.launcher(tools).start(UDID, bundle_id="--output-log=C:/x")
        self.assertEqual(ctx.exception.code, "invalid_input")
        self.assertEqual(tools.calls, [])
        apps = {"-evil.xctrunner": {}, BUNDLE: {}}
        self.assertEqual(L.find_runner_bundle(json.dumps(apps)), [BUNDLE])
        cmd = L.Pmd3Commands(python="py").launch(UDID, BUNDLE)
        self.assertEqual(cmd[cmd.index("--") + 1:], [BUNDLE])

    def test_sem_lzfse_cai_para_o_go_ios(self):
        def spec(nome):
            return None if nome in ("lzfse", "pylzss") else object()

        with patch.object(L.importlib.util, "find_spec", side_effect=spec), \
             patch.object(L, "find_go_ios", return_value="ios.exe"):
            self.assertIsInstance(L.default_commands(), L.GoIOSCommands)
        with patch.object(L.importlib.util, "find_spec", return_value=object()):
            self.assertIsInstance(L.default_commands(), L.Pmd3Commands)

    def _montagem_presa(self, tools):
        presos = []
        popen_original = tools.popen

        def popen(cmd, **kwargs):
            if "auto-mount" in cmd:
                proc = FakeProc(cmd)  # nunca termina sozinho
                presos.append(proc)
                return proc
            return popen_original(cmd, **kwargs)

        tools.popen = popen
        return presos

    def test_cancelar_durante_a_montagem_encerra_o_comando(self):
        tools = FakeTools()
        presos = self._montagem_presa(tools)
        voltas = {"n": 0}

        def cancelado():
            voltas["n"] += 1
            return voltas["n"] > 4

        with self.assertRaises(RequestCancelledError):
            self.launcher(tools).start(UDID, cancelled=cancelado)
        self.assertIsNotNone(presos[0].returncode, "a montagem ficou rodando")

    def test_montagem_que_estoura_o_prazo_e_encerrada(self):
        tools = FakeTools()
        presos = self._montagem_presa(tools)
        tempo = iter(range(0, 100_000, 100))
        with self.assertRaises(EngineError) as ctx:
            self.launcher(tools, clock=lambda: float(next(tempo))).start(UDID)
        self.assertIn("nao respondeu", str(ctx.exception))
        self.assertIsNotNone(presos[0].returncode)


class TestValidade(Base):
    def test_dias_restantes_e_aviso(self):
        relogio = {"agora": AGORA}
        store = L.SignatureStore(lambda: self.state, now=lambda: relogio["agora"])
        info = store.record_success(UDID, BUNDLE, None)
        self.assertEqual(info["signature_days_left"], 7)
        relogio["agora"] = AGORA + dt.timedelta(days=5, hours=1)
        info = store.latest_for(UDID)
        self.assertEqual(info["signature_days_left"], 1)
        self.assertTrue(info["signature_warning"])
        relogio["agora"] = AGORA + dt.timedelta(days=9)
        self.assertEqual(store.latest_for(UDID)["signature_days_left"], 0)

    def test_funcionar_depois_do_vencimento_conta_como_reassinado(self):
        relogio = {"agora": AGORA}
        store = L.SignatureStore(lambda: self.state, now=lambda: relogio["agora"])
        store.record_success(UDID, BUNDLE, None)
        relogio["agora"] = AGORA + dt.timedelta(days=3)
        self.assertEqual(store.record_success(UDID, BUNDLE, None)["signature_days_left"], 4)
        relogio["agora"] = AGORA + dt.timedelta(days=8)
        self.assertEqual(store.record_success(UDID, BUNDLE, None)["signature_days_left"], 7)

    def test_sem_registro(self):
        store = L.SignatureStore(lambda: self.state)
        self.assertIsNone(store.latest_for(UDID))


def _png_b64(size=(30, 60)) -> str:
    buf = io.BytesIO()
    Image.new("RGB", size, "red").save(buf, format="PNG")
    return base64.b64encode(buf.getvalue()).decode()


class TestPrintPeloWDA(unittest.TestCase):
    def test_iphone_fisico_nao_chama_xcrun(self):
        resposta = MagicMock(status_code=200)
        resposta.json.return_value = {"value": _png_b64()}
        with patch("requests.get", return_value=resposta) as get, \
             patch("mobaile.adapters.ios_wda.subprocess.run") as run:
            img = IOSBridge("http://127.0.0.1:8100").take_screenshot(UDID, fmt="jpeg")
        run.assert_not_called()
        self.assertEqual(get.call_args[0][0], "http://127.0.0.1:8100/screenshot")
        self.assertEqual(img.size, (30, 60))

    def test_simulador_continua_no_simctl(self):
        with patch("mobaile.adapters.ios_wda.subprocess.run",
                   return_value=MagicMock(returncode=1, stdout=b"")) as run, \
             patch("requests.get") as get:
            IOSBridge().take_screenshot("6F1B2C3D-1111-2222-3333-444455556666")
        self.assertEqual(run.call_args[0][0][:3], ["xcrun", "simctl", "io"])
        get.assert_not_called()

    def test_tamanho_em_pontos_pelo_wda(self):
        resposta = MagicMock()
        resposta.json.return_value = {"value": {"width": 390, "height": 844}}
        with patch("requests.get", return_value=resposta):
            self.assertEqual(IOSBridge().window_size(), (390, 844))


class TestVigia(unittest.TestCase):
    def test_iphone_por_cabo_entra_depois_do_simulador(self):
        ios = MagicMock()
        ios.list_booted_simulators.return_value = []
        ios.list_physical_devices.return_value = [
            {"udid": UDID, "name": "iPhone de Ana"},
            {"udid": "a" * 40, "name": "Bloqueado", "problem": "Desbloqueie o iPhone e tente de novo."},
        ]
        avisos = []
        w = DeviceWatcher(adb_bridge=MagicMock(), ios_bridge=ios, target_platform="ios",
                          on_device_changed=lambda p, d: avisos.append((p, d)))
        self.assertEqual(w.poll_once(), UDID)
        self.assertEqual(avisos, [("ios", UDID)])

        ios.list_booted_simulators.return_value = [("SIM-1", "iPhone 16")]
        w.reset_current()
        self.assertEqual(w.poll_once(), "SIM-1")


class TestServidor(unittest.TestCase):
    def setUp(self):
        from mobaile.rpc.server import EngineServer

        self.out = io.StringIO()
        self.server = EngineServer(out=self.out)
        self.addCleanup(self.server.shutdown)

    def call(self, method, params=None):
        return self.server.handle_message(
            json.dumps({"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}}))

    def ok(self, method, params=None):
        resposta = self.call(method, params)
        self.assertNotIn("error", resposta, resposta.get("error"))
        return resposta["result"]

    def test_iphone_fisico_usa_o_lancador_e_nao_o_appium(self):
        with patch.object(self.server.wda_launcher, "start", return_value={"wda_running": True, "mode": "device"}) as st, \
             patch.object(self.server.appium, "ensure_wda") as appium:
            res = self.ok("wda.start", {"udid": UDID, "bundle_id": BUNDLE, "enable_developer_mode": True})
        appium.assert_not_called()
        self.assertEqual(res["mode"], "device")
        args, kwargs = st.call_args
        self.assertEqual(args, (UDID,))
        self.assertEqual(kwargs["bundle_id"], BUNDLE)
        self.assertTrue(kwargs["enable_developer_mode"])

    def test_simulador_continua_no_appium(self):
        sim = "6F1B2C3D-1111-2222-3333-444455556666"
        with patch.object(self.server.wda_launcher, "start") as st, \
             patch.object(self.server.appium, "ensure_wda", return_value=(True, "no ar")):
            res = self.ok("wda.start", {"udid": sim})
        st.assert_not_called()
        self.assertEqual(res, {"udid": sim, "message": "no ar", "wda_running": True})

    def test_sem_xcode_e_sem_udid_escolhe_o_iphone_conectado(self):
        from mobaile.domain.errors import ToolNotFoundError

        with patch.object(self.server.ios, "list_all_simulators", side_effect=ToolNotFoundError("sem xcrun")), \
             patch.object(self.server.ios, "list_physical_devices", return_value=[{"udid": UDID, "name": "x"}]), \
             patch.object(self.server.wda_launcher, "start", return_value={"wda_running": True}) as st:
            self.ok("wda.start")
        self.assertEqual(st.call_args[0], (UDID,))

    def test_sem_nada_conectado_explica(self):
        with patch.object(self.server.ios, "list_all_simulators", return_value=[]), \
             patch.object(self.server.ios, "list_physical_devices", return_value=[]):
            erro = self.call("wda.start")["error"]
        self.assertIn("iPhone conectado por cabo", erro["message"])

    def test_bundle_invalido_e_recusado(self):
        erro = self.call("wda.start", {"udid": UDID, "bundle_id": "a; rm -rf"})["error"]
        self.assertEqual(erro["data"]["code"], "invalid_input")

    def test_status_traz_dias_da_assinatura_do_iphone_da_sessao(self):
        pasta = tempfile.TemporaryDirectory()
        self.addCleanup(pasta.cleanup)
        self.server.wda_launcher.signatures = L.SignatureStore(
            lambda: Path(pasta.name) / "s.json", now=lambda: AGORA)
        self.server.wda_launcher.signatures.record_success(UDID, BUNDLE, None)
        self.ok("session.select_device", {"platform": "ios", "device_id": UDID})
        with patch.object(self.server.ios, "is_wda_running", return_value=False), \
             patch.object(self.server.appium, "is_running", return_value=False):
            res = self.ok("wda.status")
        self.assertEqual(res["signature_days_left"], 7)
        self.assertIn("launcher_phase", res)
        self.assertIn("appium_url", res)

    def test_wda_stop(self):
        with patch.object(self.server.wda_launcher, "stop", return_value={"stopped": True, "processes": 3}):
            self.assertEqual(self.ok("wda.stop"), {"stopped": True, "processes": 3})

    def test_devices_list_inclui_iphone_fisico(self):
        with patch.object(self.server.ios, "list_booted_simulators", return_value=[("SIM-1", "iPhone 16")]), \
             patch.object(self.server.ios, "list_physical_devices",
                          return_value=[{"udid": UDID, "name": "iPhone de Ana", "ios_version": "18.1"},
                                        {"udid": "a" * 40, "name": "Velho", "problem": "Desbloqueie"}]):
            devices = self.ok("devices.list", {"platform": "ios"})["devices"]
        self.assertEqual([d["kind"] for d in devices], ["simulator", "physical", "physical"])
        self.assertTrue(devices[1]["ready"])
        self.assertFalse(devices[2]["ready"])
        self.assertEqual(devices[2]["problem"], "Desbloqueie")

    def test_print_do_iphone_da_sessao_vem_do_wda(self):
        self.ok("session.select_device", {"platform": "ios", "device_id": UDID})
        with patch.object(self.server.ios, "wda_screenshot", return_value=Image.new("RGB", (1170, 2532))) as shot, \
             patch("mobaile.adapters.ios_wda.subprocess.run") as run:
            res = self.ok("screen.size")
        run.assert_not_called()
        shot.assert_called()
        self.assertEqual(res, {"width": 1170, "height": 2532})


if __name__ == "__main__":
    unittest.main()
