"""Receptor AirPlay (3.33.0): comando, PIN, eventos do UxPlay, quedas e RPC."""

from __future__ import annotations

import io
import json
import os
import sys
import tempfile
import textwrap
import time
import unittest
from pathlib import Path
from unittest import mock

from mobaile import compat
from mobaile.adapters import airplay
from mobaile.domain.errors import EngineError, InvalidInputError


def _esperar(cond, prazo=10.0):
    fim = time.monotonic() + prazo
    while time.monotonic() < fim:
        if cond():
            return True
        time.sleep(0.05)
    return False


class TestBasico(unittest.TestCase):
    def test_pin_tem_quatro_digitos_sem_zero_na_frente(self):
        for _ in range(200):
            pin = airplay.new_pin()
            self.assertRegex(pin, r"^[1-9]\d{3}$")

    def test_comando_sem_pin_por_padrao_portas_fixas_e_sem_sufixo(self):
        # 3.33.1: o UxPlay 1.73.7 recusa o PIN do iOS 27.
        cmd = airplay.build_command("uxplay.exe", "Mo baile", None)
        self.assertEqual(cmd[:5], ["uxplay.exe", "-n", "Mo baile", "-nh", "-p"])
        self.assertNotIn("-pin", cmd)

    def test_comando_com_pin_quando_pedido(self):
        cmd = airplay.build_command("uxplay.exe", "Mo baile", "4321")
        self.assertEqual(cmd[:7], ["uxplay.exe", "-n", "Mo baile", "-nh", "-pin", "4321", "-p"])

    def test_gstreamer_usa_so_os_plugins_do_pacote(self):
        with tempfile.TemporaryDirectory() as tmp:
            plugins = Path(tmp) / "lib" / "gstreamer-1.0"
            plugins.mkdir(parents=True)
            env = airplay.child_env(str(Path(tmp) / "uxplay.exe"))
        self.assertEqual(env["GST_PLUGIN_PATH"], str(plugins))
        self.assertEqual(env["GST_PLUGIN_SYSTEM_PATH"], str(plugins))

    def test_uxplay_do_pacote_vem_antes_do_sistema(self):
        with tempfile.TemporaryDirectory() as tmp:
            pasta = Path(tmp) / "uxplay"
            pasta.mkdir()
            exe = pasta / compat.executable_name("uxplay")
            exe.write_bytes(b"")
            with mock.patch.dict(os.environ, {"MOBAILE_AIRPLAY_TOOLS_DIR": tmp}):
                self.assertEqual(airplay.locate_uxplay(), str(exe))

    def test_mensagens_de_queda(self):
        self.assertIn("Bonjour", airplay.exit_message(["ERROR: could not load dnssd.dll"], 1))
        self.assertIn("portas", airplay.exit_message(["bind failed: address already in use"], 1))
        self.assertIn("código 3", airplay.exit_message(["algo"], 3))


class TestEventos(unittest.TestCase):
    def setUp(self):
        self.avisos = []
        self.rx = airplay.AirPlayReceiver(notify=lambda m, d: self.avisos.append((m, d)), uxplay_path="x")

    def test_conexao_video_e_desconexao_viram_notificacoes(self):
        for linha in ("connection request from iPhone de Francisco (iPhone11,8) with deviceID = 11:22",
                      "Accepted IPv4 client on socket 1234, port 7000",
                      "Accepted IPv6 client on socket 1235",
                      "Begin streaming to GStreamer video pipeline",
                      "Connection closed on socket 1234",
                      "Connection closed on socket 1235"):
            self.rx.handle_line(linha)
        metodos = [m for m, _ in self.avisos]
        self.assertEqual(metodos, ["airplay.connected", "airplay.streaming", "airplay.disconnected"])
        self.assertEqual(self.avisos[0][1]["client"], "iPhone de Francisco")
        self.assertFalse(self.rx.connected)

    def test_pareamento_fecha_uma_conexao_e_abre_outra_sem_cair(self):
        # Visto com iPhone de verdade: a conexão do pareamento fecha e outra abre.
        for linha in ("Accepted IPv6 client on socket 8840, port 7000",
                      "Accepted IPv6 client on socket 8836, port 7000",
                      "Connection closed on socket 8840",
                      "Begin streaming to GStreamer video pipeline"):
            self.rx.handle_line(linha)
        self.assertEqual([m for m, _ in self.avisos], ["airplay.connected", "airplay.streaming"])
        self.assertTrue(self.rx.streaming)
        self.rx.handle_line("Connection closed on socket 8836")
        self.assertEqual(self.avisos[-1][0], "airplay.disconnected")

    def test_linha_qualquer_nao_muda_nada(self):
        self.rx.handle_line("raop_rtp_mirror starting mirroring")
        self.assertEqual(self.avisos, [])


class TestProcesso(unittest.TestCase):
    """UxPlay falso: um script Python que escreve as linhas de verdade."""

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(lambda: __import__("shutil").rmtree(self.tmp, ignore_errors=True))
        bonjour = mock.patch.object(airplay, "dns_sd_available", return_value=True)
        bonjour.start()
        self.addCleanup(bonjour.stop)

    def _rx(self, corpo: str, avisos: list):
        script = self.tmp / "uxplay_falso.py"
        script.write_text(textwrap.dedent(corpo), encoding="utf-8")
        rx = airplay.AirPlayReceiver(notify=lambda m, d: avisos.append((m, d)), uxplay_path=sys.executable)
        patcher = mock.patch.object(airplay, "build_command",
                                    side_effect=lambda exe, nome, pin: [sys.executable, str(script), nome, str(pin)])
        patcher.start()
        self.addCleanup(patcher.stop)
        self.addCleanup(rx.stop)
        return rx

    def test_sobe_com_pin_avisa_conexao_e_para_sem_erro(self):
        avisos = []
        rx = self._rx("""
            import sys, time
            print("Accepted IPv4 client on socket 7", flush=True)
            print("Begin streaming to GStreamer video pipeline", flush=True)
            time.sleep(60)
        """, avisos)
        with mock.patch.object(airplay, "log_path", return_value=self.tmp / "airplay.log"):
            st = rx.start("Mo baile")
        self.assertIsNone(st["pin"])
        self.assertTrue(st["running"])
        self.assertTrue(_esperar(lambda: any(m == "airplay.streaming" for m, _ in avisos)))
        streaming = next(d for m, d in avisos if m == "airplay.streaming")
        self.assertEqual(streaming["pid"], rx.pid)
        rx.stop()
        time.sleep(0.5)
        self.assertFalse(rx.is_running())
        self.assertIn("Begin streaming", (self.tmp / "airplay.log").read_text(encoding="utf-8"))
        self.assertFalse(any(m == "airplay.exited" for m, _ in avisos))
        self.assertIsNone(rx.status()["pin"])

    def test_queda_sozinho_vira_airplay_exited(self):
        avisos = []
        rx = self._rx("print('ERROR: could not load dnssd.dll'); raise SystemExit(2)\n", avisos)
        rx.start()
        self.assertTrue(_esperar(lambda: any(m == "airplay.exited" for m, _ in avisos)))
        msg = next(d for m, d in avisos if m == "airplay.exited")["message"]
        self.assertIn("Bonjour", msg)

    def test_pin_novo_a_cada_inicio(self):
        avisos = []
        rx = self._rx("import time; time.sleep(60)\n", avisos)
        pins = set()
        for nome in ("Mo baile", "Mo baile 2", "Mo baile 3"):
            pins.add(rx.start(nome, pin=True)["pin"])
        self.assertGreaterEqual(len(pins), 2)

    def test_recusa_nome_estranho_e_sem_bonjour(self):
        rx = airplay.AirPlayReceiver(uxplay_path=sys.executable)
        with self.assertRaises(InvalidInputError):
            rx.start("Mo baile; rm -rf")
        with mock.patch.object(airplay, "dns_sd_available", return_value=False),              self.assertRaises(EngineError) as ctx:
            rx.start()
        self.assertIn("Bonjour", str(ctx.exception))

    def test_sem_uxplay_explica(self):
        rx = airplay.AirPlayReceiver(uxplay_path=None)
        rx.uxplay_path = None
        with self.assertRaises(EngineError) as ctx:
            rx.start()
        self.assertIn("UxPlay", str(ctx.exception))


class TestRPC(unittest.TestCase):
    def setUp(self):
        from mobaile.rpc.server import EngineServer

        self.out = io.StringIO()
        self.server = EngineServer(out=self.out)
        self.addCleanup(self.server.shutdown)

    def call(self, method, params=None):
        return self.server.handle_message(
            json.dumps({"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}}))

    def test_status_e_stop_respondem_sem_uxplay(self):
        st = self.call("airplay.status")["result"]
        for chave in ("available", "bonjour", "running", "pin", "ports"):
            self.assertIn(chave, st)
        self.assertEqual(st["ports"]["tcp"], [7000, 7001, 7100])
        self.assertTrue(self.call("airplay.stop")["result"]["stopped"])

    def test_notificacao_do_receptor_sai_pelo_motor(self):
        self.server.airplay.notify("airplay.connected", {"client": "iPhone"})
        self.assertIn('"airplay.connected"', self.out.getvalue())

    def test_snapshot_sem_iphone_de_cabo_explica(self):
        self.call("session.select_device", {"platform": "android", "device_id": "emulator-5554"})
        erro = self.call("ios_screen.snapshot")["error"]
        self.assertIn("iPhone", erro["message"])

    def test_snapshot_devolve_png_da_tela(self):
        from mobaile.adapters import ios_screen

        png = io.BytesIO()
        from PIL import Image

        Image.new("RGB", (6, 13), "blue").save(png, "PNG")
        udid = "00008020-001549180128402E"
        with mock.patch.object(ios_screen, "snapshot", return_value=png.getvalue()) as foto:
            self.call("session.select_device", {"platform": "ios", "device_id": udid})
            res = self.call("ios_screen.snapshot")["result"]
        foto.assert_called_once_with(udid)
        self.assertEqual((res["width"], res["height"], res["format"]), (6, 13, "png"))


if __name__ == "__main__":
    unittest.main()
