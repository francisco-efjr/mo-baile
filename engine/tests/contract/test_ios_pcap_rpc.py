"""Contrato de `ios_pcap.*`: rede do iPhone por cabo pelo pcapd.

Sem iPhone: a captura do servidor e trocada por uma falsa. O que se prova aqui
e a fronteira (parametros, formato da resposta, notificacao `proxy.event`), e
nao o pcapd, que fica em `tests/unit/test_ios_pcap.py`.
"""

from __future__ import annotations

import io
import json
import unittest
from unittest.mock import patch

from mobaile.adapters import ios_device_log
from mobaile.domain.models import NetworkEvent
from mobaile.rpc import contract
from mobaile.rpc.server import EngineServer

UDID = "00008110-001A2B3C4D5E6F70"
CHAVES_DO_RESUMO = {
    "running", "device_id", "file", "process_filter", "started_at", "packets", "bytes",
    "ignored_packets", "pending_bytes", "error", "connections", "dns",
}


class CapturaFalsa:
    def __init__(self, server: EngineServer):
        self.server = server
        self.chamadas: list[tuple] = []
        self.rodando = False

    def is_running(self):
        return self.rodando

    def _resumo(self, limit=500):
        return {
            "running": self.rodando, "device_id": UDID, "file": "/tmp/x.pcapng", "process_filter": None,
            "started_at": 1.0, "packets": 4, "bytes": 900, "ignored_packets": 0, "pending_bytes": 0,
            "error": None, "dns": [],
            "connections": [{"id": 1, "host": "api.exemplo.com", "port": 443}][:limit],
        }

    def start(self, udid, process=None):
        self.chamadas.append(("start", udid, process))
        self.rodando = True
        # Igual a captura de verdade: conexao pronta sai pelo canal do proxy.
        self.server.proxy.emit_event(NetworkEvent(
            id=self.server.proxy.get_next_event_id(), timestamp=1.0, time_str="00:00:01.000", method="CONNECT",
            url="https://api.exemplo.com:443", host="api.exemplo.com", path=":443", status_code=200,
            status_text="Conexão encerrada", protocol="pcap", is_tunnel=True, request_bytes=10, response_bytes=20,
        ))
        return self._resumo(limit=0)

    def stop(self):
        self.chamadas.append(("stop",))
        self.rodando = False
        return self._resumo(limit=0)

    def summary(self, limit=500, refresh=False):
        self.chamadas.append(("summary", limit))
        return self._resumo(limit)


class TestIosPcapRpc(unittest.TestCase):
    def setUp(self):
        self.out = io.StringIO()
        self.server = EngineServer(out=self.out)
        self.addCleanup(self.server.shutdown)
        self.falsa = CapturaFalsa(self.server)
        self.server.ios_pcap = self.falsa

    def call(self, method, params=None):
        return self.server.handle_message(
            json.dumps({"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}}))

    def ok(self, method, params=None):
        response = self.call(method, params)
        self.assertNotIn("error", response, response.get("error"))
        return response["result"]

    def test_metodos_declarados_na_fila_de_servicos(self):
        for nome in ("ios_pcap.start", "ios_pcap.stop", "ios_pcap.summary"):
            self.assertEqual(contract.lane_of(nome), contract.LANE_SERVICES)
            self.assertIn(nome, self.server.methods)

    def test_start_com_udid_e_processo(self):
        resultado = self.ok("ios_pcap.start", {"udid": UDID, "process": "MeuApp"})
        self.assertEqual(set(resultado), CHAVES_DO_RESUMO)
        self.assertTrue(resultado["running"])
        self.assertEqual(self.falsa.chamadas[0], ("start", UDID, "MeuApp"))

    def test_conexao_chega_como_proxy_event_com_origem_pcap(self):
        self.ok("ios_pcap.start", {"udid": UDID})
        linhas = [json.loads(linha) for linha in self.out.getvalue().splitlines() if linha.strip()]
        eventos = [n["params"] for n in linhas if n.get("method") == "proxy.event"]
        self.assertEqual(len(eventos), 1)
        self.assertEqual((eventos[0]["protocol"], eventos[0]["is_tunnel"]), ("pcap", True))
        self.assertEqual(self.ok("proxy.events")["events"][0]["protocol"], "pcap")

    def test_sem_udid_usa_o_primeiro_iphone_confiado(self):
        aparelhos = [{"udid": "AAAA-1111", "problem": "Desbloqueie o iPhone e tente de novo."},
                     {"udid": UDID, "name": "iPhone"}]
        with patch.object(ios_device_log, "is_available", return_value=True), \
                patch.object(ios_device_log, "list_devices", return_value=aparelhos):
            self.ok("ios_pcap.start")
        self.assertEqual(self.falsa.chamadas[0], ("start", UDID, None))

    def test_sem_iphone_e_erro_claro(self):
        with patch.object(ios_device_log, "is_available", return_value=True), \
                patch.object(ios_device_log, "list_devices", return_value=[]):
            erro = self.call("ios_pcap.start")["error"]
        self.assertEqual(erro["data"]["code"], "device_not_found")

    def test_parametros_invalidos_sao_recusados(self):
        for params in ({"udid": 'x"; rm -rf /'}, {"udid": UDID, "process": 12}, {"udid": UDID, "process": "x" * 65}):
            with self.subTest(params=params):
                erro = self.call("ios_pcap.start", params)["error"]
                self.assertEqual(erro["data"]["code"], "invalid_input")
        self.assertEqual(self.falsa.chamadas, [])

    def test_summary_e_stop(self):
        self.ok("ios_pcap.start", {"udid": UDID})
        resumo = self.ok("ios_pcap.summary", {"limit": 10})
        self.assertEqual(set(resumo), CHAVES_DO_RESUMO)
        self.assertEqual(resumo["connections"][0]["host"], "api.exemplo.com")
        self.assertEqual(self.falsa.chamadas[-1], ("summary", 10))
        self.assertFalse(self.ok("ios_pcap.stop")["running"])
        self.assertEqual(self.call("ios_pcap.summary", {"limit": 0})["error"]["data"]["code"], "invalid_input")


class TestCapturaRealNoServidor(unittest.TestCase):
    def test_summary_sem_captura_devolve_o_formato_vazio(self):
        server = EngineServer(out=io.StringIO())
        self.addCleanup(server.shutdown)
        resposta = server.handle_message(json.dumps(
            {"jsonrpc": "2.0", "id": 1, "method": "ios_pcap.summary", "params": {}}))["result"]
        self.assertEqual(set(resposta), CHAVES_DO_RESUMO)
        self.assertFalse(resposta["running"])
        self.assertEqual(resposta["connections"], [])
