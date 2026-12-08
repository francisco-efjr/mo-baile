"""Regressoes da revisao da rede do iPhone por pcap.

Ciclo da captura (corrida entre starts, filho que morre sozinho, thread de
sessao antiga, escada de parada), limites do leitor (transporte fora do pacote
IP, SNI que invade a extensao seguinte) e o laco de selecao no Windows.
"""

from __future__ import annotations

import asyncio
import io
import subprocess
import sys
import textwrap
import threading
import time

import pcapng_sintetico as sint
from test_ios_pcap import UDID, _filho_falso

from mobaile import compat
from mobaile.adapters import ios_device_log, ios_pcap
from mobaile.adapters.pcapng_reader import PcapngReader, decode_packet, parse_tls_sni

# ---------------------------------------------------------------- ciclo

FILHO_QUE_MORRE = textwrap.dedent(
    """
    import json, sys
    dados = open(sys.argv[1], "rb").read()
    print(json.dumps({"status": "ready"}), flush=True)
    with open(sys.argv[2], "wb", buffering=0) as fh:
        fh.write(dados)
    """
)


def test_dois_starts_ao_mesmo_tempo_sobem_um_filho_so(monkeypatch, tmp_path):
    _filho_falso(monkeypatch, tmp_path)
    popen_real = subprocess.Popen
    subidos = []

    def contar(*args, **kwargs):
        subidos.append(args)
        return popen_real(*args, **kwargs)

    monkeypatch.setattr(ios_pcap.subprocess, "Popen", contar)
    captura = ios_pcap.IOSPcapCapture(emit=lambda e: None, next_id=lambda: 1, poll_interval=0.05)
    threads = [threading.Thread(target=captura.start, args=(UDID,)) for _ in range(2)]
    for t in threads:
        t.start()
    for t in threads:
        t.join(15)
    try:
        assert len(subidos) == 1 and captura.is_running()
    finally:
        captura.stop()


def test_filho_que_morre_sozinho_e_recolhido_e_a_leitura_para(monkeypatch, tmp_path):
    _filho_falso(monkeypatch, tmp_path)
    script = tmp_path / "morre.py"
    script.write_text(FILHO_QUE_MORRE, encoding="utf-8")
    fonte = tmp_path / "fonte.pcapng"
    monkeypatch.setattr(ios_pcap, "capture_command",
                        lambda udid, out: [sys.executable, str(script), str(fonte), str(out)])
    eventos = []
    captura = ios_pcap.IOSPcapCapture(emit=eventos.append, next_id=lambda: len(eventos) + 1, poll_interval=0.05)
    captura.start(UDID)
    proc = captura._proc
    prazo = time.time() + 10
    while time.time() < prazo and captura.is_running():
        time.sleep(0.05)
    assert not captura.is_running()
    assert proc.returncode is not None and proc.stdout.closed  # recolhido, pipe fechado
    assert captura._stop.is_set()  # a leitura do arquivo desta sessao parou
    assert captura.summary()["error"] == "A captura do iPhone parou sozinha."
    final = captura.stop()  # ainda entrega as conexoes que faltavam
    assert final["packets"] == 10
    assert sorted(e.host for e in eventos) == ["api.exemplo.com", "v6.exemplo.com"]


def test_thread_de_sessao_antiga_nao_mexe_na_nova():
    captura = ios_pcap.IOSPcapCapture(emit=lambda e: None, next_id=lambda: 1)
    captura._generation = 2
    captura._running = True

    class ProcAntigo:
        stdout = io.StringIO("")
        returncode = 0

        def wait(self, timeout=None):
            return 0

    parada, pronto = threading.Event(), threading.Event()
    pronto.set()
    captura._read_child(ProcAntigo(), 1, parada, pronto)
    assert captura._running is True and captura._error is None


def test_escada_continua_quando_um_degrau_e_recusado(monkeypatch):
    degraus = []

    def sinalizar(proc, step):
        degraus.append(step)
        if step == "interrupt":
            raise PermissionError("negado")

    class Proc:
        stdout = None
        vivo = True

        def poll(self):
            return None if self.vivo else 0

        def wait(self, timeout=None):
            if degraus[-1] == "terminate":
                self.vivo = False
                return 0
            raise subprocess.TimeoutExpired("x", timeout)

    monkeypatch.setattr(compat, "signal_process_group", sinalizar)
    ios_pcap._stop_child(Proc())
    assert degraus == ["interrupt", "terminate"]


def test_escada_para_quando_o_grupo_ja_acabou(monkeypatch):
    degraus = []

    def sinalizar(proc, step):
        degraus.append(step)
        raise ProcessLookupError

    class Proc:
        stdout = None

        def poll(self):
            return None

    monkeypatch.setattr(compat, "signal_process_group", sinalizar)
    ios_pcap._stop_child(Proc())
    assert degraus == ["interrupt"]


def test_fechar_stdout_engole_erro_de_pipe_em_uso():
    class Pipe:
        def close(self):
            raise ValueError("I/O operation on closed file")

    class Proc:
        stdout = Pipe()

    ios_pcap._close_stdout(Proc())  # nao levanta


# ---------------------------------------------------------------- leitor


def _decodifica(frame: bytes):
    (pacote,) = PcapngReader().feed(sint.shb() + sint.idb() + sint.epb(frame, 1))
    return decode_packet(pacote)


def test_ip_total_menor_que_o_cabecalho_com_enchimento_ethernet_e_ignorado():
    frame = bytearray(sint.tcp("10.0.0.1", 1000, "10.0.0.2", 443, payload=b"abc"))
    frame[16:18] = (20).to_bytes(2, "big")  # total_length so do IP: o TCP seria enchimento
    assert _decodifica(bytes(frame)) is None


def test_tcp_com_data_offset_menor_que_20_e_ignorado():
    frame = bytearray(sint.tcp("10.0.0.1", 1000, "10.0.0.2", 443, payload=b"abc"))
    frame[14 + 20 + 12] = 2 << 4  # doff = 8 bytes
    assert _decodifica(bytes(frame)) is None


def test_tcp_e_udp_cortados_no_cabecalho_sao_ignorados():
    tcp = bytearray(sint.tcp("10.0.0.1", 1000, "10.0.0.2", 443)[: 14 + 20 + 16])
    tcp[16:18] = (36).to_bytes(2, "big")
    assert _decodifica(bytes(tcp)) is None
    udp = bytearray(sint.udp("10.0.0.1", 1000, "10.0.0.2", 53, b"")[: 14 + 20 + 6])
    udp[16:18] = (26).to_bytes(2, "big")
    assert _decodifica(bytes(udp)) is None


def _hello_com_extensoes(exts: bytes) -> bytes:
    hello = b"\x03\x03" + b"\x11" * 32 + b"\x00" + b"\x00\x02\x13\x01" + b"\x01\x00"
    hello += len(exts).to_bytes(2, "big") + exts
    hs = b"\x01" + len(hello).to_bytes(3, "big") + hello
    return b"\x16\x03\x01" + len(hs).to_bytes(2, "big") + hs


def test_sni_vazio_nao_le_a_extensao_seguinte():
    seguinte = b"\x00\x10\x00\x0b" + b"\x00\x09\x00\x00\x06abc.de"  # parece uma lista de nomes
    assert parse_tls_sni(_hello_com_extensoes(b"\x00\x00\x00\x00" + seguinte)) is None


def test_lista_de_sni_maior_que_a_extensao_e_recusada():
    # Lista diz 64 bytes e o nome diz 6, mas a extensao acaba depois de "abc":
    # antes, o nome era completado com os bytes da extensao seguinte.
    nome = b"\x00\x00\x06abc"
    ext = b"\x00\x00" + (2 + len(nome)).to_bytes(2, "big") + b"\x00\x40" + nome
    assert parse_tls_sni(_hello_com_extensoes(ext + b"\x00\x10\x00\x04\x00\x02h2")) is None


def test_nome_inteiro_dentro_da_extensao_ainda_vale_com_lista_exagerada():
    nome = b"\x00\x00\x03abc"
    ext = b"\x00\x00" + (2 + len(nome)).to_bytes(2, "big") + b"\x00\x40" + nome
    assert parse_tls_sni(_hello_com_extensoes(ext + b"\x00\x10\x00\x04\x00\x02h2")) == "abc"


def test_sni_valido_continua_sendo_lido():
    assert parse_tls_sni(sint.client_hello("api.exemplo.com")) == "api.exemplo.com"


# ---------------------------------------------------------------- Windows


def test_filho_do_log_usa_o_laco_de_selecao_no_windows(monkeypatch):
    class Politica:
        pass

    escolhidas = []
    monkeypatch.setattr(compat, "IS_WINDOWS", True)
    monkeypatch.setattr(asyncio, "WindowsSelectorEventLoopPolicy", Politica, raising=False)
    monkeypatch.setattr(asyncio, "set_event_loop_policy", escolhidas.append)
    monkeypatch.setattr(asyncio, "run", lambda coro: coro.close())
    monkeypatch.setattr(ios_device_log, "is_available", lambda: True)
    assert ios_device_log.main(["list"]) == 0
    assert len(escolhidas) == 1 and isinstance(escolhidas[0], Politica)

    escolhidas.clear()
    monkeypatch.setattr(compat, "IS_WINDOWS", False)
    ios_device_log.use_selector_loop_on_windows()
    assert escolhidas == []
