"""Contrato JSON-RPC entre o motor e o front SwiftUI.

Este arquivo e a especificacao executavel da fronteira. Se um teste daqui
quebrar, o front quebra junto: e o sinal de que a mudanca precisa de versao
nova do contrato, e nao de um ajuste silencioso.
"""

import io
import json
import unittest
from typing import ClassVar
from unittest.mock import MagicMock, patch

from PIL import Image

from mobaile.domain.models import AutomationStep, LocatorStrategy
from mobaile.rpc import protocol
from mobaile.rpc.server import EngineServer


class ContractBase(unittest.TestCase):
    def setUp(self):
        self.out = io.StringIO()
        self.server = EngineServer(out=self.out)
        self.addCleanup(self.server.shutdown)

    def call(self, method, params=None, request_id=1):
        return self.server.handle_message(
            json.dumps({"jsonrpc": "2.0", "id": request_id, "method": method, "params": params or {}})
        )

    def ok(self, method, params=None):
        response = self.call(method, params)
        self.assertNotIn("error", response, f"{method} devolveu erro: {response.get('error')}")
        return response["result"]

    def erro(self, method, params=None):
        response = self.call(method, params)
        self.assertIn("error", response, f"{method} deveria ter falhado")
        return response["error"]

    def notificacoes(self):
        return [json.loads(linha) for linha in self.out.getvalue().splitlines() if linha.strip()]


class TestEnvelope(ContractBase):
    def test_resposta_segue_o_envelope_jsonrpc(self):
        response = self.call("engine.info")
        self.assertEqual(response["jsonrpc"], "2.0")
        self.assertEqual(response["id"], 1)
        self.assertIn("result", response)

    def test_json_invalido_vira_parse_error(self):
        self.assertEqual(self.server.handle_message("{isso nao e json")["error"]["code"], protocol.PARSE_ERROR)

    def test_envelope_errado_e_recusado(self):
        response = self.server.handle_message(json.dumps({"id": 1, "method": "engine.info"}))
        self.assertEqual(response["error"]["code"], protocol.INVALID_REQUEST)

    def test_metodo_desconhecido(self):
        self.assertEqual(self.erro("nao.existe")["code"], protocol.METHOD_NOT_FOUND)

    def test_params_precisa_ser_objeto(self):
        response = self.server.handle_message(
            json.dumps({"jsonrpc": "2.0", "id": 1, "method": "engine.info", "params": [1, 2]})
        )
        self.assertEqual(response["error"]["code"], protocol.INVALID_PARAMS)

    def test_metodo_com_tipo_invalido_nao_derruba_o_transporte(self):
        for method in ([], {}, 1, True, None):
            with self.subTest(method=method):
                response = self.server.handle_message(json.dumps(
                    {"jsonrpc": "2.0", "id": 7, "method": method, "params": {}}
                ))
                self.assertEqual(response["error"]["code"], protocol.INVALID_REQUEST)
                self.assertEqual(self.ok("codegen.steps"), {"steps": []})

    def test_params_vazio_de_tipo_invalido_tambem_e_recusado(self):
        for params in ([], "", 0, False, None):
            with self.subTest(params=params):
                response = self.server.handle_message(json.dumps(
                    {"jsonrpc": "2.0", "id": 7, "method": "engine.info", "params": params}
                ))
                self.assertEqual(response["error"]["code"], protocol.INVALID_PARAMS)

    def test_notificacao_nao_gera_resposta(self):
        self.assertIsNone(
            self.server.handle_message(json.dumps({"jsonrpc": "2.0", "method": "engine.info"}))
        )

    def test_erro_de_dominio_carrega_codigo_estavel(self):
        erro = self.erro("hierarchy.dump")
        self.assertEqual(erro["code"], protocol.ENGINE_ERROR)
        self.assertEqual(erro["data"]["code"], "invalid_input")


class TestFlowLifecycle(ContractBase):
    def start_flow(self, execution):
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})
        with patch.object(self.server.codegen, "get_steps", return_value=[MagicMock()]), \
             patch("mobaile.rpc.server.flows.verify_preconditions", return_value=(True, "ok")), \
             patch("mobaile.rpc.server.flows.generate_hidden_runner_script", return_value="/tmp/test-flow.py"), \
             patch("mobaile.rpc.server.flows.run_flow_in_background", return_value=execution):
            return self.ok("flow.run", {"runner": "coordinates"})

    def passo_gravado(self):
        return AutomationStep(
            step_num=1, action_type="click", var_name="btn_entrar", element_name="Entrar",
            class_name="android.widget.Button", strategy=LocatorStrategy.ID,
            locator_value="(AppiumBy.ID, 'br.app:id/btn_entrar')", coords=(540, 480),
        )

    def test_android_roda_pelo_localizador_por_padrao_e_o_stop_chega_a_thread(self):
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})
        with patch.object(self.server.codegen, "get_steps", return_value=[self.passo_gravado()]), \
             patch("mobaile.rpc.server.flows.verify_preconditions", return_value=(True, "ok")), \
             patch("mobaile.rpc.server.flows.generate_hidden_runner_script") as script, \
             patch("mobaile.rpc.server.maestro_flow.FlowThread") as thread:
            inicio = self.ok("flow.run")
        self.assertEqual(inicio, {"running": True, "steps": 1, "runner": "locator"})
        script.assert_not_called()
        flow = thread.call_args.args[0]
        self.assertEqual(len(flow.steps), 1, "um item de topo por passo gravado, para o flow.step")
        thread.return_value.start.assert_called_once()
        # O leitor e o backend chegam ao aparelho: sem o `backend`, a espera de
        # uma leitura do AUT-1 morreria em silencio, so mais lenta.
        aparelho = thread.call_args.args[1]
        with patch.object(self.server.adb, "get_ui_hierarchy", return_value="<hierarchy/>"):
            aparelho.hierarchy()
        self.assertTrue(aparelho.reads_wait_for_idle)
        self.assertTrue(self.ok("flow.stop")["stopped"])
        thread.return_value.cancel.assert_called_once()

    def test_parar_entre_a_trava_e_o_start_nao_inicia_o_runner(self):
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})
        leitor = self.server._leitor_do_flow

        def leitor_com_parar(serial):
            self.server.flow_stop({})
            return leitor(serial)

        with patch.object(self.server.codegen, "get_steps", return_value=[self.passo_gravado()]), \
             patch("mobaile.rpc.server.flows.verify_preconditions", return_value=(True, "ok")), \
             patch.object(self.server, "_leitor_do_flow", side_effect=leitor_com_parar), \
             patch("mobaile.rpc.server.maestro_flow.FlowThread") as thread:
            self.assertIn("error", self.call("flow.run"))
        thread.return_value.start.assert_not_called()
        self.assertFalse(self.ok("flow.status")["running"])

    def test_aparelho_sem_sessao_do_appium_recusa_antes_de_ocupar_o_aparelho(self):
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})
        self.server._android_backend["emulator-5554"] = "appium"
        with patch.object(self.server.codegen, "get_steps", return_value=[self.passo_gravado()]), \
             patch.object(self.server.appium, "ensure_android_session", return_value=(False, "sem appium")), \
             patch("mobaile.rpc.server.maestro_flow.FlowThread") as thread:
            self.assertIn("pelo Appium", self.erro("flow.run")["message"])
        thread.assert_not_called()
        self.assertFalse(self.ok("flow.status")["running"])

    def test_ios_segue_no_script_de_coordenadas(self):
        self.ok("session.select_device", {"platform": "ios", "device_id": "00008110-001234560E12345A"})
        with patch.object(self.server.codegen, "get_steps", return_value=[self.passo_gravado()]), \
             patch("mobaile.rpc.server.flows.verify_preconditions", return_value=(True, "ok")), \
             patch("mobaile.rpc.server.flows.generate_hidden_runner_script", return_value="/tmp/t.py"), \
             patch("mobaile.rpc.server.flows.run_flow_in_background", return_value=MagicMock()), \
             patch("mobaile.rpc.server.maestro_flow.FlowThread") as thread:
            inicio = self.ok("flow.run")
        self.assertEqual(inicio["runner"], "coordinates")
        thread.assert_not_called()

    def test_runner_desconhecido_e_recusado(self):
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})
        with patch.object(self.server.codegen, "get_steps", return_value=[self.passo_gravado()]):
            self.assertIn("runner invalido", self.erro("flow.run", {"runner": "magico"})["message"])

    def test_flow_stop_encaminha_cancelamento_ao_processo(self):
        execution = MagicMock()
        self.assertTrue(self.start_flow(execution)["running"])
        self.assertTrue(self.ok("flow.stop")["stopped"])
        execution.cancel.assert_called_once()
        self.assertTrue(self.ok("flow.status")["cancelled"])

    def test_shutdown_cancela_o_fluxo_em_execucao(self):
        execution = MagicMock()
        self.start_flow(execution)
        self.server.shutdown()
        execution.cancel.assert_called_once()

    def test_shutdown_durante_pre_condicoes_nao_inicia_processo_depois(self):
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})

        def preconditions(**_kwargs):
            self.server.shutdown()
            return True, "ok"

        with patch.object(self.server.codegen, "get_steps", return_value=[MagicMock()]), \
             patch("mobaile.rpc.server.flows.verify_preconditions", side_effect=preconditions), \
             patch("mobaile.rpc.server.flows.generate_hidden_runner_script", return_value="/tmp/test-flow.py"), \
             patch("mobaile.rpc.server.flows.run_flow_in_background") as run:
            self.assertIn("error", self.call("flow.run", {"runner": "coordinates"}))
        run.assert_not_called()
        self.assertFalse(self.ok("flow.status")["running"])


class TestSuperficie(ContractBase):
    METODOS_ESPERADOS: ClassVar[set[str]] = {
        "engine.info", "engine.shutdown", "session.select_device", "devices.list",
        "devices.watch_start", "devices.watch_stop",
        "diagnostics.check", "setup.check", "home.summary", "home.forget_recent", "simulators.list", "simulators.boot", "simulators.shutdown",
        "emulators.list", "emulators.boot", "wda.start", "wda.status",
        "screen.capture", "screen.size", "hierarchy.dump", "hierarchy.element_at",
        "input.tap", "input.text", "stream.start", "stream.stop", "stream.stats",
        "scrcpy.start", "scrcpy.stop", "scrcpy.status",
        "proxy.start", "proxy.stop", "proxy.events", "proxy.clear", "proxy.diagnose",
        "netlog.start", "netlog.stop",
        "analytics.start", "analytics.stop", "analytics.events", "analytics.clear",
        "codegen.record", "codegen.steps", "codegen.reset", "session.correlate",
    }

    def test_superficie_publica_nao_encolhe_sem_aviso(self):
        expostos = set(self.ok("engine.info")["methods"])
        self.assertEqual(self.METODOS_ESPERADOS - expostos, set(), "metodo do contrato desapareceu")

    def test_engine_info_traz_o_diagnostico_da_maquina(self):
        info = self.ok("engine.info")
        for chave in ("version", "platform", "adb_path", "adb_available", "scrcpy_available", "wda_url", "proxy"):
            self.assertIn(chave, info)


class TestSessao(ContractBase):
    def test_seleciona_dispositivo(self):
        resultado = self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})
        self.assertEqual(resultado, {"platform": "android", "device_id": "emulator-5554"})

    def test_serial_malicioso_e_recusado_na_fronteira(self):
        erro = self.erro("session.select_device", {"platform": "android", "device_id": 'x"; rm -rf /'})
        self.assertEqual(erro["data"]["code"], "invalid_input")

    def test_plataforma_invalida_e_recusada(self):
        self.assertEqual(
            self.erro("session.select_device", {"platform": "symbian"})["data"]["code"], "invalid_input"
        )

    def test_operacao_sem_dispositivo_falha_com_mensagem_util(self):
        erro = self.erro("input.tap", {"x": 10, "y": 10})
        self.assertIn("dispositivo", erro["message"].lower())


class TestValidacaoDeParametros(ContractBase):
    def setUp(self):
        super().setUp()
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})

    def test_coordenada_negativa(self):
        self.assertEqual(self.erro("input.tap", {"x": -1, "y": 10})["data"]["code"], "invalid_input")

    def test_coordenada_ausente(self):
        self.assertEqual(self.erro("input.tap", {})["data"]["code"], "invalid_input")

    def test_texto_invalido_vira_erro_tipado_e_nao_ok_falso(self):
        # Encontrado em QA: o adapter recusava o texto internamente e devolvia
        # False, então a interface recebia {"ok": false} sem motivo nenhum.
        erro = self.erro("input.text", {"text": "linha1\nlinha2"})
        self.assertEqual(erro["data"]["code"], "invalid_input")
        self.assertIn("controle", erro["message"].lower())

    def test_texto_gigante_tambem_e_recusado_na_fronteira(self):
        erro = self.erro("input.text", {"text": "a" * 5000})
        self.assertEqual(erro["data"]["code"], "invalid_input")

    def test_element_at_exige_hierarquia_carregada(self):
        erro = self.erro("hierarchy.element_at", {"x": 5, "y": 5})
        self.assertIn("hierarchy.dump", erro["message"])


class TestFluxoDeInspecao(ContractBase):
    XML = (
        '<hierarchy rotation="0">'
        '<node class="android.widget.Button" text="Continuar" clickable="true"'
        ' bounds="[10,20][110,70]" resource-id="br.app:id/btn_ok" package="br.app"/>'
        "</hierarchy>"
    )

    def setUp(self):
        super().setUp()
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})

    def test_dump_parseia_e_element_at_localiza(self):
        with patch.object(self.server.adb, "get_ui_hierarchy", return_value=self.XML):
            dump = self.ok("hierarchy.dump")
        self.assertEqual(dump["count"], 1)
        elemento = dump["elements"][0]
        self.assertEqual(elemento["display_name"], "Continuar")
        self.assertEqual(elemento["chip_type"], "B")

        achado = self.ok("hierarchy.element_at", {"x": 60, "y": 45})["element"]
        self.assertEqual(achado["resource_id"], "br.app:id/btn_ok")

    def test_gravacao_gera_page_object_e_acao(self):
        with patch.object(self.server.adb, "get_ui_hierarchy", return_value=self.XML):
            self.ok("hierarchy.dump")
        gravado = self.ok("codegen.record", {"x": 60, "y": 45, "strategy": "id"})
        self.assertIn("BOTAO", gravado["var_name"])
        self.assertIn("AppiumBy", gravado["object_code"])
        self.assertEqual(gravado["step_count"], 1)

        self.assertEqual(len(self.ok("codegen.steps")["steps"]), 1)
        self.ok("codegen.reset")
        self.assertEqual(len(self.ok("codegen.steps")["steps"]), 0)

    def test_clique_fora_de_qualquer_elemento_grava_passo_por_posicao(self):
        """Regressao: clicar em area vazia recusava a gravacao.

        `codegen.record` levantava "Nenhum elemento encontrado nessa
        coordenada" quando o ponto nao caia em no nenhum da arvore. No front
        nativo isso virava clique que nao faz nada: area vazia, canvas de jogo
        e componente desenhado a mao nao aparecem na arvore de acessibilidade,
        e e justamente ai que o passo por coordenada e a unica saida.

        A interface Tk ja sintetizava esse elemento por conta propria, ou seja,
        a regra existia num lugar so e o outro front falhava em silencio.
        """
        with patch.object(self.server.adb, "get_ui_hierarchy", return_value=self.XML):
            self.ok("hierarchy.dump")

        # O XML da suite cobre [10,20]-[110,70]; este ponto esta fora dele.
        gravado = self.ok("codegen.record", {"x": 900, "y": 1600, "strategy": "position"})

        self.assertEqual(gravado["step_count"], 1)
        self.assertEqual(gravado["element"]["text"], "pos_900_1600")
        self.assertEqual(gravado["element"]["bounds"], [900, 1600, 900, 1600])
        self.assertTrue(gravado["element"]["clickable"])
        # A coordenada fica no passo, que e o que a execucao repete; o codigo
        # exibido segue o padrao do Page Object e nao a carrega.
        passos = self.ok("codegen.steps")["steps"]
        self.assertEqual(passos[-1]["coords"], [900, 1600])

    def test_toque_em_area_vazia_no_modo_auto_grava_a_coordenada(self):
        """O `pos_x_y` do sintetico nao existe na tela: no ranking, o xpath com
        ele vencia a coordenada e a reproducao procurava um texto que nunca casa."""
        with patch.object(self.server.adb, "get_ui_hierarchy", return_value=self.XML):
            self.ok("hierarchy.dump")
        self.ok("codegen.record", {"x": 900, "y": 1600, "strategy": "auto"})
        passo = self.ok("codegen.steps")["steps"][-1]
        self.assertEqual(passo["strategy"], "position")
        self.assertEqual(passo["coords"], [900, 1600])

    def test_elemento_sintetico_usa_a_classe_da_plataforma_ativa(self):
        """iOS e Android nomeiam o no generico de formas diferentes, e o codigo
        gerado carrega esse nome. Trocar a plataforma tem de trocar a classe."""
        with patch.object(self.server.adb, "get_ui_hierarchy", return_value=self.XML):
            self.ok("hierarchy.dump")

        android = self.ok("codegen.record", {"x": 900, "y": 1600})
        self.assertEqual(android["element"]["class_name"], "android.view.View")

        # Trocar de plataforma limpa a hierarquia carregada, entao o dump e
        # refeito pela fonte do iOS antes de gravar de novo.
        self.ok("session.select_device", {"platform": "ios", "device_id": "SIMULADOR"})
        with patch.object(self.server.ios, "get_ui_hierarchy", return_value=self.XML):
            self.ok("hierarchy.dump")
        ios = self.ok("codegen.record", {"x": 900, "y": 1600})
        self.assertEqual(ios["element"]["class_name"], "XCUIElementTypeOther")

    def test_estrategia_invalida_e_recusada(self):
        with patch.object(self.server.adb, "get_ui_hierarchy", return_value=self.XML):
            self.ok("hierarchy.dump")
        self.assertEqual(
            self.erro("codegen.record", {"x": 60, "y": 45, "strategy": "adivinhacao"})["data"]["code"],
            "invalid_input",
        )

    def test_captura_devolve_png_em_base64_com_dimensoes(self):
        with patch.object(self.server.adb, "take_screenshot", return_value=Image.new("RGB", (1080, 2400), "black")):
            captura = self.ok("screen.capture", {"max_width": 300})
        self.assertEqual(captura["width"], 300)
        self.assertEqual(captura["source_width"], 1080)
        self.assertTrue(captura["png_base64"].startswith("iVBOR"), "deve ser PNG em base64")


class TestDeteccaoAutomatica(ContractBase):
    def test_vigia_liga_e_desliga(self):
        self.assertTrue(self.ok("devices.watch_start", {"poll_interval": 0.05})["watching"])
        self.assertFalse(self.ok("devices.watch_stop")["watching"])

    def test_desligar_e_idempotente(self):
        self.assertFalse(self.ok("devices.watch_stop")["watching"])
        self.assertFalse(self.ok("devices.watch_stop")["watching"])

    def test_ligar_duas_vezes_substitui_o_vigia_anterior(self):
        self.ok("devices.watch_start", {"poll_interval": 0.05})
        self.assertTrue(self.ok("devices.watch_start", {"poll_interval": 0.05})["watching"])
        self.ok("devices.watch_stop")

    def test_aparelho_detectado_vira_alvo_da_sessao(self):
        import time
        from unittest.mock import patch
        with patch.object(self.server.adb, "list_devices", return_value=[("emulator-5554", "device")]):
            self.ok("devices.watch_start", {"poll_interval": 0.02})
            deadline = time.time() + 2.0
            while self.server.device_id is None and time.time() < deadline:
                time.sleep(0.02)
            self.ok("devices.watch_stop")

        self.assertEqual(self.server.device_id, "emulator-5554")
        avisos = [n for n in self.notificacoes() if n.get("method") == "device.changed"]
        self.assertGreaterEqual(len(avisos), 1)
        self.assertEqual(avisos[0]["params"]["device_id"], "emulator-5554")


class TestAmbienteEInicializacao(ContractBase):
    """O que a tela de estado vazio consome."""

    def test_diagnostico_traz_as_duas_plataformas_com_checagens(self):
        resultado = self.ok("diagnostics.check")
        self.assertEqual(set(resultado), {"ios", "android"})
        for plataforma in ("ios", "android"):
            bloco = resultado[plataforma]
            self.assertIn("title", bloco)
            self.assertIn("ready", bloco)
            self.assertGreater(len(bloco["checks"]), 0)
            for check in bloco["checks"]:
                self.assertEqual(set(check), {"label", "state", "detail", "action"})
                self.assertIn(check["state"], {"ok", "warn", "error", "busy", "off"})

    def test_setup_traz_grupos_areas_e_proximo_passo(self):
        resultado = self.ok("setup.check")
        self.assertEqual(set(resultado), {"system", "python", "groups", "features", "pending", "next_step"})
        self.assertEqual(resultado["groups"][0]["id"], "motor")
        for grupo in resultado["groups"]:
            for c in grupo["components"]:
                self.assertEqual(
                    set(c), {"id", "label", "state", "detail", "required", "install", "link", "needed_for"},
                )
        self.assertEqual(
            [f["id"] for f in resultado["features"]], ["page_objects", "network", "analytics", "report"],
        )
        self.assertIsInstance(resultado["pending"], int)

    def test_diagnostico_nao_inventa_dispositivo_conectado(self):
        # O cartao antigo trazia um visto verde fixo em "Dispositivo conectado".
        from unittest.mock import patch
        with patch.object(self.server.adb, "is_available", return_value=True), \
             patch.object(self.server.adb, "list_devices", return_value=[]), \
             patch.object(self.server.adb, "list_avds", return_value=[]):
            android = self.ok("diagnostics.check")["android"]
        estados = {c["label"]: c["state"] for c in android["checks"]}
        self.assertNotEqual(estados.get("Dispositivo autorizado"), "ok")
        self.assertFalse(android["ready"])

    def test_listagem_de_simuladores(self):
        from unittest.mock import patch
        amostra = [{"udid": "A", "name": "iPhone 16", "state": "Shutdown",
                    "runtime": "iOS 18.0", "booted": False}]
        with patch.object(self.server.ios, "list_all_simulators", return_value=amostra):
            resultado = self.ok("simulators.list")
        self.assertEqual(resultado["simulators"][0]["udid"], "A")

    def test_boot_sem_udid_escolhe_o_primeiro(self):
        from unittest.mock import patch
        amostra = [{"udid": "A", "name": "iPhone 16", "state": "Shutdown",
                    "runtime": "iOS 18.0", "booted": False}]
        with patch.object(self.server.ios, "list_all_simulators", return_value=amostra), \
             patch.object(self.server.ios, "boot_simulator", return_value=(True, "Simulador iniciado.")) as boot:
            resultado = self.ok("simulators.boot")
        boot.assert_called_once()
        self.assertEqual(resultado["udid"], "A")
        self.assertTrue(resultado["booted"])

    def test_boot_prefere_simulador_ja_ligado(self):
        from unittest.mock import patch
        amostra = [
            {"udid": "A", "name": "iPhone 16", "state": "Shutdown", "runtime": "iOS 18.0", "booted": False},
            {"udid": "B", "name": "iPhone SE", "state": "Booted", "runtime": "iOS 18.0", "booted": True},
        ]
        with patch.object(self.server.ios, "list_all_simulators", return_value=amostra), \
             patch.object(self.server.ios, "boot_simulator", return_value=(True, "ja estava ligado")):
            self.assertEqual(self.ok("simulators.boot")["udid"], "B")

    def test_boot_sem_simulador_instalado_explica(self):
        from unittest.mock import patch
        with patch.object(self.server.ios, "list_all_simulators", return_value=[]):
            erro = self.erro("simulators.boot")
        self.assertIn("Nenhum simulador", erro["message"])

    def test_status_do_wda_expoe_o_estado_do_appium(self):
        resultado = self.ok("wda.status")
        self.assertEqual(
            set(resultado),
            {"wda_running", "appium_installed", "appium_running", "appium_url", "wda_url",
             # iPhone fisico sem Mac (ADR 0010): lancador e validade da assinatura.
             "launcher_phase", "launcher_udid", "launcher_bundle_id", "launcher_tool", "launcher_error",
             "signature_days_left", "signature_expires_at", "signature_source", "signature_warning"},
        )

    def test_wda_sem_simulador_ligado_explica_a_ordem(self):
        from unittest.mock import patch
        with patch.object(self.server.ios, "list_all_simulators", return_value=[]):
            erro = self.erro("wda.start")
        self.assertIn("simulador", erro["message"].lower())

    def test_wda_start_delega_ao_appium(self):
        from unittest.mock import patch
        ligado = [{"udid": "B", "name": "iPhone 16", "state": "Booted",
                   "runtime": "iOS 18.0", "booted": True}]
        with patch.object(self.server.ios, "list_all_simulators", return_value=ligado), \
             patch.object(self.server.appium, "ensure_wda", return_value=(True, "WebDriverAgent no ar.")) as ensure:
            resultado = self.ok("wda.start")
        ensure.assert_called_once()
        self.assertEqual(ensure.call_args.args[0], "B")
        self.assertTrue(resultado["wda_running"])

    def test_falha_do_appium_chega_como_erro_de_dominio(self):
        from unittest.mock import patch
        ligado = [{"udid": "B", "name": "iPhone 16", "state": "Booted",
                   "runtime": "iOS 18.0", "booted": True}]
        with patch.object(self.server.ios, "list_all_simulators", return_value=ligado), \
             patch.object(self.server.appium, "ensure_wda",
                          return_value=(False, "xcodebuild failed with code 65")):
            erro = self.erro("wda.start")
        self.assertIn("xcodebuild", erro["message"])

    def test_boot_de_emulador_sem_avd_explica(self):
        from unittest.mock import patch
        with patch.object(self.server.adb, "list_avds", return_value=[]):
            self.assertIn("AVD", self.erro("emulators.boot")["message"])


class TestStreamingPorNotificacao(ContractBase):
    def setUp(self):
        super().setUp()
        self.ok("session.select_device", {"platform": "android", "device_id": "emulator-5554"})

    def test_quadros_chegam_como_notificacao(self):
        import time
        with patch.object(self.server.adb, "take_screenshot", return_value=Image.new("RGB", (400, 800), "black")):
            self.ok("stream.start", {"fps": 30, "max_width": 200})
            time.sleep(0.3)
            estatisticas = self.ok("stream.stats")
            self.ok("stream.stop")

        quadros = [n for n in self.notificacoes() if n.get("method") == "stream.frame"]
        self.assertGreaterEqual(len(quadros), 1)
        self.assertNotIn("id", quadros[0], "notificacao nao carrega id")
        # 3.6: o quadro do espelho e JPEG por padrao, em `image_base64`.
        self.assertEqual(quadros[0]["params"]["format"], "jpeg")
        self.assertIn("image_base64", quadros[0]["params"])
        self.assertNotIn("png_base64", quadros[0]["params"])

        # As metricas viajam com o quadro. Sem isso o front precisava de uma ida
        # e volta de `stream.stats` por quadro, e o laco de notificacoes dele
        # ficava parado esperando a resposta.
        for chave in ("fps", "capture_ms", "skipped"):
            self.assertIn(chave, quadros[0]["params"], f"{chave} deveria vir junto com o quadro")
        self.assertTrue(estatisticas["running"])
        self.assertGreater(estatisticas["frames_captured"], 0)

class TestScrcpy(ContractBase):
    def test_scrcpy_status_responde_com_disponibilidade(self):
        status = self.ok("scrcpy.status")
        self.assertIn("available", status)
        self.assertIn("running", status)

    def test_scrcpy_start_exige_dispositivo(self):
        # Com o binario presente, o que falta e o aparelho. Sem o patch o teste
        # dependia de o scrcpy estar instalado na maquina (no CI nao esta).
        with patch.object(self.server.scrcpy, "is_available", return_value=True):
            erro = self.erro("scrcpy.start")
        self.assertEqual(erro["data"]["code"], "invalid_input")

    def test_scrcpy_start_sem_binario_explica_como_instalar(self):
        with patch.object(self.server.scrcpy, "is_available", return_value=False):
            erro = self.erro("scrcpy.start")
        self.assertEqual(erro["data"]["code"], "engine_error")
        self.assertIn("brew install scrcpy", erro["message"] + json.dumps(erro.get("data", {})))

    def test_scrcpy_stop_e_idempotente(self):
        resultado = self.ok("scrcpy.stop")
        self.assertTrue(resultado["stopped"])
        self.assertFalse(resultado["running"])


if __name__ == "__main__":
    unittest.main()


class TestAnalyticsIOSFisico(ContractBase):
    """De onde vem o tagueamento no iOS: simulador da sessao ou iPhone por cabo."""

    UDID = "00008020-000000000000001A"
    IPHONE: ClassVar[dict] = {"udid": UDID, "name": "iPhone", "ios_version": "18.7", "connection": "USB"}

    def setUp(self):
        super().setUp()
        self.start = patch.object(self.server.analytics, "start", return_value=True).start()
        patch("mobaile.adapters.ios_device_log.is_available", return_value=True).start()
        self.listar = patch("mobaile.adapters.ios_device_log.list_devices", return_value=[self.IPHONE]).start()
        self.addCleanup(patch.stopall)

    def test_sem_simulador_o_automatico_usa_o_iphone_por_cabo(self):
        self.ok("session.select_device", {"platform": "ios"})
        resultado = self.ok("analytics.start")
        self.assertEqual(resultado["source"], "ios_device")
        self.assertEqual(resultado["device_id"], self.UDID)
        self.start.assert_called_once_with(platform="ios", device_id=self.UDID, ios_physical=True)

    def test_com_simulador_o_automatico_fica_no_simulador(self):
        patch("mobaile.compat.IS_MACOS", True).start()
        self.ok("session.select_device", {"platform": "ios", "device_id": "SIM-UDID-1"})
        self.ok("analytics.start")
        self.assertFalse(self.start.call_args.kwargs.get("ios_physical", False))
        self.listar.assert_not_called()

    def test_no_windows_o_aparelho_da_sessao_e_o_iphone_por_cabo(self):
        # Fora do Mac nao ha simulador: o UDID da sessao e o iPhone fisico.
        patch("mobaile.compat.IS_MACOS", False).start()
        self.ok("session.select_device", {"platform": "ios", "device_id": self.UDID})
        resultado = self.ok("analytics.start")
        self.assertEqual(resultado["source"], "ios_device")
        self.start.assert_called_once_with(platform="ios", device_id=self.UDID, ios_physical=True)
        self.listar.assert_not_called()

    def test_origem_explicita_vence_o_simulador(self):
        self.ok("session.select_device", {"platform": "ios", "device_id": "SIM-UDID-1"})
        self.ok("analytics.start", {"ios_source": self.UDID})
        self.start.assert_called_once_with(platform="ios", device_id=self.UDID, ios_physical=True)

    def test_sem_simulador_nem_iphone_explica_o_que_falta(self):
        self.listar.return_value = []
        self.ok("session.select_device", {"platform": "ios"})
        erro = self.erro("analytics.start")
        self.assertEqual(erro["data"]["code"], "device_not_found")
        self.assertIn("iPhone", erro["message"])

    def test_iphone_bloqueado_repassa_o_motivo(self):
        self.listar.return_value = [{**self.IPHONE, "problem": "Desbloqueie o iPhone e tente de novo."}]
        self.ok("session.select_device", {"platform": "ios"})
        erro = self.erro("analytics.start")
        self.assertEqual(erro["data"]["code"], "device_not_ready")
        self.assertIn("Desbloqueie", erro["message"])

    def test_udid_malicioso_e_recusado(self):
        self.ok("session.select_device", {"platform": "ios"})
        erro = self.erro("analytics.start", {"ios_source": 'x"; rm -rf /'})
        self.assertEqual(erro["data"]["code"], "invalid_input")

    def test_lista_iphones(self):
        self.assertEqual(self.ok("analytics.ios_devices"), {"available": True, "devices": [self.IPHONE]})

    def test_lista_sem_pymobiledevice3_diz_como_instalar(self):
        with patch("mobaile.adapters.ios_device_log.is_available", return_value=False):
            resultado = self.ok("analytics.ios_devices")
        self.assertFalse(resultado["available"])
        self.assertIn("pip install pymobiledevice3", resultado["hint"])
