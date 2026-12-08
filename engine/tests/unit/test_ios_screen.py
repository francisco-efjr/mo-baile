"""Tela do iPhone sem WDA (3.31.0): quadros do filho, erros e parada."""

from __future__ import annotations

import io
import json
import sys
import textwrap
import time
import unittest
from pathlib import Path
from typing import ClassVar
from unittest import mock

from mobaile.adapters import ios_screen
from mobaile.domain.errors import InvalidInputError

UDID = "00008020-001549180128402E"


def _png(cor: int) -> bytes:
    from PIL import Image

    buf = io.BytesIO()
    Image.new("RGB", (4, 8), (cor, 0, 0)).save(buf, "PNG")
    return buf.getvalue()


class TestQuadros(unittest.TestCase):
    def test_ida_e_volta(self):
        buf = io.BytesIO()
        ios_screen.write_message(buf, b"S", b'{"status":"ready"}')
        ios_screen.write_message(buf, b"F", b"\x89PNG..")
        buf.seek(0)
        self.assertEqual(ios_screen.read_message(buf), (b"S", b'{"status":"ready"}'))
        self.assertEqual(ios_screen.read_message(buf), (b"F", b"\x89PNG.."))
        self.assertIsNone(ios_screen.read_message(buf))

    def test_quadro_cortado_e_fim(self):
        buf = io.BytesIO()
        ios_screen.write_message(buf, b"F", b"0123456789")
        buf = io.BytesIO(buf.getvalue()[:-3])
        self.assertIsNone(ios_screen.read_message(buf))

    def test_tamanho_absurdo_e_recusado(self):
        buf = io.BytesIO(b"F" + (ios_screen.MAX_FRAME_BYTES + 1).to_bytes(4, "big"))
        with self.assertRaises(ValueError):
            ios_screen.read_message(buf)

    def test_comando_do_filho(self):
        cmd = ios_screen.stream_command(UDID, 0.2)
        self.assertEqual(cmd[1:5], ["-m", ios_screen.MODULE, "stream", UDID])
        self.assertEqual(cmd[-2:], ["--interval", "0.200"])


class TestMensagens(unittest.TestCase):
    def test_modo_desenvolvedor(self):
        self.assertIn("Modo de desenvolvedor", ios_screen.friendly_error("DeveloperModeIsNotEnabledError"))
        self.assertIn("Modo de desenvolvedor", ios_screen.friendly_error("X", "Developer Mode is disabled"))

    def test_desconhecido_diz_o_nome(self):
        self.assertIn("Boom", ios_screen.friendly_error("Boom", "detalhe"))


def _filho_falso(tmp: Path, corpo: str) -> callable:
    script = tmp / "filho.py"
    script.write_text(textwrap.dedent(corpo), encoding="utf-8")
    return lambda _udid: [sys.executable, str(script)]


class TestCaptura(unittest.TestCase):
    def setUp(self):
        import tempfile

        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(lambda: __import__("shutil").rmtree(self.tmp, ignore_errors=True))
        patcher = mock.patch.object(ios_screen.ios_device_log, "is_available", return_value=True)
        patcher.start()
        self.addCleanup(patcher.stop)

    def _esperar(self, cond, prazo=10.0):
        fim = time.monotonic() + prazo
        while time.monotonic() < fim:
            if cond():
                return True
            time.sleep(0.05)
        return False

    def test_guarda_a_imagem_mais_recente_e_para(self):
        png1, png2 = _png(10), _png(200)
        cmd = _filho_falso(self.tmp, f"""
            import struct, sys, time
            out = sys.stdout.buffer
            def msg(t, b):
                out.write(t + struct.pack(">I", len(b)) + b); out.flush()
            msg(b"S", b'{{"status":"ready"}}')
            msg(b"F", {png1!r})
            msg(b"F", {png2!r})
            time.sleep(60)
        """)
        cap = ios_screen.IOSScreenCapture(command=cmd)
        cap.start(UDID)
        try:
            self.assertTrue(self._esperar(lambda: (cap.latest() or (b"", 0))[1] >= 2))
            dados, seq = cap.latest()
            self.assertEqual(dados, png2)
            self.assertEqual(seq, 2)
            self.assertTrue(cap.ready)
            self.assertTrue(cap.is_running())
        finally:
            inicio = time.monotonic()
            cap.stop()
        self.assertFalse(cap.is_running())
        self.assertLess(time.monotonic() - inicio, 15)
        self.assertIsNone(cap.error)  # parada pedida nao vira erro

    def test_erro_do_filho_chega_ao_aviso(self):
        avisos = []
        erro = json.dumps({"error": "Ligue o Modo de desenvolvedor"}).encode()
        cmd = _filho_falso(self.tmp, f"""
            import struct, sys
            out = sys.stdout.buffer
            b = {erro!r}
            out.write(b"S" + struct.pack(">I", len(b)) + b); out.flush()
        """)
        cap = ios_screen.IOSScreenCapture(on_error=avisos.append, command=cmd)
        cap.start(UDID)
        self.assertTrue(self._esperar(lambda: bool(avisos)))
        self.assertIn("Modo de desenvolvedor", avisos[0])
        self.assertEqual(cap.error, avisos[0])
        cap.stop()

    def test_filho_que_morre_sem_explicar_vira_erro_claro(self):
        avisos = []
        cmd = _filho_falso(self.tmp, "import sys; sys.exit(3)\n")
        cap = ios_screen.IOSScreenCapture(on_error=avisos.append, command=cmd)
        cap.start(UDID)
        self.assertTrue(self._esperar(lambda: bool(avisos)))
        self.assertIn("cabo", avisos[0])
        cap.stop()

    def test_udid_invalido_e_recusado(self):
        cap = ios_screen.IOSScreenCapture(command=lambda u: [sys.executable, "-c", "pass"])
        with self.assertRaises(InvalidInputError):
            cap.start("../../etc")


class _TelaFalsa:
    """Substitui o IOSScreenCapture no servidor: entrega uma imagem fixa."""

    instancias: ClassVar[list] = []

    def __init__(self, on_error=None, **_):
        self.on_error = on_error
        self.parada = False
        self.udid = None
        _TelaFalsa.instancias.append(self)

    def start(self, udid):
        self.udid = udid

    def latest(self):
        return (_png(90), 1)

    def is_running(self):
        return not self.parada

    def stop(self):
        self.parada = True


class TestEspelhoSemWDA(unittest.TestCase):
    """iPhone de cabo sem WDA: o espelho so exibe a tela, pelo Instruments."""

    def setUp(self):
        from mobaile.rpc.server import EngineServer

        self.out = io.StringIO()
        self.server = EngineServer(out=self.out)
        self.addCleanup(self.server.shutdown)
        _TelaFalsa.instancias.clear()

    def call(self, method, params=None):
        return self.server.handle_message(
            json.dumps({"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}}))

    def _notas(self, metodo):
        return [json.loads(linha)["params"] for linha in self.out.getvalue().splitlines() if f"\"{metodo}\"" in linha]

    def test_iphone_fisico_sem_wda_usa_a_tela_do_instruments(self):
        import mobaile.rpc.server as rpc_server

        with mock.patch.object(rpc_server, "IOSScreenCapture", _TelaFalsa),              mock.patch.object(self.server.ios, "is_wda_running", return_value=False):
            self.call("session.select_device", {"platform": "ios", "device_id": UDID})
            resultado = self.call("stream.start", {"fps": 10, "max_width": 400})["result"]
            self.assertEqual(resultado["source"], "ios_screenshot")
            prazo = time.monotonic() + 3
            while not self._notas("stream.frame") and time.monotonic() < prazo:
                time.sleep(0.02)
            self.call("stream.stop")
        self.assertTrue(self._notas("stream.frame"), "nenhum quadro saiu")
        tela = _TelaFalsa.instancias[0]
        self.assertEqual(tela.udid, UDID)
        self.assertTrue(tela.parada, "stream.stop deve parar o filho da tela")

    def test_erro_da_tela_vira_stream_error(self):
        import mobaile.rpc.server as rpc_server

        with mock.patch.object(rpc_server, "IOSScreenCapture", _TelaFalsa),              mock.patch.object(self.server.ios, "is_wda_running", return_value=False):
            self.call("session.select_device", {"platform": "ios", "device_id": UDID})
            self.call("stream.start", {"fps": 10})
            _TelaFalsa.instancias[0].on_error("Ligue o Modo de desenvolvedor")
            self.call("stream.stop")
        erros = self._notas("stream.error")
        self.assertEqual(erros, [{"device_id": UDID, "message": "Ligue o Modo de desenvolvedor"}])

    def test_simulador_nao_usa_a_tela_do_instruments(self):
        from PIL import Image

        import mobaile.rpc.server as rpc_server

        with mock.patch.object(rpc_server, "IOSScreenCapture", _TelaFalsa),              mock.patch.object(self.server.ios, "take_screenshot", return_value=Image.new("RGB", (4, 8))),              mock.patch.object(rpc_server, "MJPEGReader") as leitor:
            leitor.return_value.start.return_value = False
            self.call("session.select_device", {"platform": "ios", "device_id": "A1B2C3D4-1111-2222-3333-444455556666"})
            resultado = self.call("stream.start", {"fps": 10})["result"]
            self.call("stream.stop")
        self.assertEqual(resultado["source"], "capture")
        self.assertEqual(_TelaFalsa.instancias, [])


if __name__ == "__main__":
    unittest.main()
