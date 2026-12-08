"""Captura de rede do iPhone pelo pcapd: comando do filho, arquivo e ciclo.

Sem iPhone: o filho e trocado por um script que grava um pcapng sintetico aos
pedacos e espera ser parado, como o de verdade.
"""

from __future__ import annotations

import os
import subprocess
import sys
import textwrap
import time

import pcapng_sintetico as sint
import pytest

from mobaile import compat
from mobaile.adapters import ios_device_log, ios_pcap
from mobaile.adapters.pcapng_reader import ConnectionTable, PcapngReader, decode_packet
from mobaile.domain.errors import AdapterError, InvalidInputError

UDID = "00008110-001A2B3C4D5E6F70"


def test_comando_roda_o_proprio_modulo_com_o_python_do_motor(tmp_path):
    destino = tmp_path / "x.pcapng"
    assert ios_pcap.capture_command(UDID, destino) == [
        sys.executable, "-m", "mobaile.adapters.ios_pcap", "capture", UDID, "--out", str(destino)]


def test_popen_no_windows_nasce_em_grupo_de_console_proprio(monkeypatch):
    monkeypatch.setattr(compat, "IS_WINDOWS", True)
    monkeypatch.setattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0x200, raising=False)
    kwargs = ios_pcap.popen_kwargs()
    assert kwargs["creationflags"] == 0x200 and "start_new_session" not in kwargs
    assert kwargs["encoding"] == "utf-8"
    assert "PYTHONPATH" in kwargs["env"]


def test_popen_no_mac_nasce_em_sessao_propria(monkeypatch):
    monkeypatch.setattr(compat, "IS_WINDOWS", False)
    kwargs = ios_pcap.popen_kwargs()
    assert kwargs["start_new_session"] is True and "creationflags" not in kwargs


def test_arquivo_novo_e_privado_e_guarda_so_as_ultimas(tmp_path, monkeypatch):
    monkeypatch.setenv("MOBAILE_LOG_DIR", str(tmp_path))
    criados = []
    for _ in range(ios_pcap.KEEP_CAPTURES + 3):
        criados.append(ios_pcap._new_capture_file(UDID))
    pasta = tmp_path / ios_pcap.CAPTURE_DIR
    restantes = sorted(pasta.glob("*.pcapng"))
    assert len(restantes) == ios_pcap.KEEP_CAPTURES
    assert criados[-1] in restantes
    assert all(UDID.replace("-", "")[:12] in p.name for p in restantes)
    if not compat.IS_WINDOWS:
        assert (criados[-1].stat().st_mode & 0o777) == 0o600


def test_evento_da_conexao_usa_o_formato_de_tunel_com_origem_pcap():
    tabela = ConnectionTable()
    for pacote in PcapngReader().feed(sint.captura_app()):
        decoded = decode_packet(pacote)
        if decoded:
            tabela.add(decoded, now=1.0)
    conexao = next(c for c in tabela.take_finished(everything=True) if c.sni == "api.exemplo.com")
    ids = iter(range(40, 50))
    evento = ios_pcap.connection_event(tabela, conexao, lambda: next(ids)).to_dict()
    assert evento["id"] == 40
    assert evento["protocol"] == "pcap" and evento["is_tunnel"] is True
    assert evento["method"] == "CONNECT"
    assert evento["url"] == "https://api.exemplo.com:443"
    assert evento["host"] == "api.exemplo.com" and evento["path"] == ":443"
    assert evento["request_headers"]["Processo"] == "MeuApp (321)"
    assert evento["request_headers"]["SNI"] == "api.exemplo.com"
    assert evento["request_bytes"] == conexao.bytes_up and evento["response_bytes"] == conexao.bytes_down
    assert evento["request_body"] == ""


def test_udid_invalido_e_recusado_antes_de_subir_filho(monkeypatch):
    monkeypatch.setattr(ios_device_log, "is_available", lambda: True)
    captura = ios_pcap.IOSPcapCapture(emit=lambda e: None, next_id=lambda: 1)
    with pytest.raises(InvalidInputError):
        captura.start("udid; rm -rf /")
    assert not captura.is_running()


def test_sem_pymobiledevice3_avisa(monkeypatch):
    monkeypatch.setattr(ios_device_log, "is_available", lambda: False)
    captura = ios_pcap.IOSPcapCapture(emit=lambda e: None, next_id=lambda: 1)
    with pytest.raises(AdapterError):
        captura.start(UDID)


FILHO_FALSO = textwrap.dedent(
    """
    import json, sys, time
    dados = open(sys.argv[1], "rb").read()
    destino = sys.argv[2]
    if sys.argv[3] == "erro":
        print(json.dumps({"error": "Desbloqueie o iPhone e tente de novo."}), flush=True)
        sys.exit(1)
    print(json.dumps({"status": "ready"}), flush=True)
    with open(destino, "wb", buffering=0) as fh:
        meio = len(dados) // 2 + 3   # corta um bloco no meio
        fh.write(dados[:meio])
        time.sleep(0.4)
        fh.write(dados[meio:])
        while True:
            time.sleep(0.1)
    """
)


def _filho_falso(monkeypatch, tmp_path, modo="ok"):
    monkeypatch.setenv("MOBAILE_LOG_DIR", str(tmp_path))
    monkeypatch.setattr(ios_device_log, "is_available", lambda: True)
    script = tmp_path / "filho.py"
    script.write_text(FILHO_FALSO, encoding="utf-8")
    fonte = tmp_path / "fonte.pcapng"
    fonte.write_bytes(sint.captura_app())
    monkeypatch.setattr(ios_pcap, "capture_command",
                        lambda udid, out: [sys.executable, str(script), str(fonte), str(out), modo])


def test_ciclo_completo_com_filho_falso(monkeypatch, tmp_path):
    _filho_falso(monkeypatch, tmp_path)
    eventos = []
    ids = iter(range(1, 100))
    captura = ios_pcap.IOSPcapCapture(emit=eventos.append, next_id=lambda: next(ids), poll_interval=0.05)
    inicio = captura.start(UDID)
    assert inicio["running"] is True and inicio["device_id"] == UDID
    assert inicio["file"].endswith(".pcapng")
    prazo = time.time() + 10
    while time.time() < prazo and captura.summary()["packets"] < 10:
        time.sleep(0.05)
    resumo = captura.summary()
    assert resumo["packets"] == 10 and resumo["pending_bytes"] == 0
    assert {c["host"] for c in resumo["connections"]} == {"api.exemplo.com", "v6.exemplo.com"}
    assert resumo["dns"][0]["name"] == "api.exemplo.com"

    final = captura.stop()
    assert final["running"] is False and not captura.is_running()
    assert final["error"] is None
    hosts = sorted(e.host for e in eventos)
    assert hosts == ["api.exemplo.com", "v6.exemplo.com"]  # cada conexao uma vez, a do DNS nao
    assert all(e.protocol == "pcap" for e in eventos)
    assert os.path.getsize(final["file"]) == len(sint.captura_app())
    captura.stop()  # parar de novo nao reentrega nada
    assert len(eventos) == 2


def test_erro_do_filho_vira_erro_amigavel(monkeypatch, tmp_path):
    _filho_falso(monkeypatch, tmp_path, modo="erro")
    captura = ios_pcap.IOSPcapCapture(emit=lambda e: None, next_id=lambda: 1, poll_interval=0.05)
    with pytest.raises(AdapterError, match="Desbloqueie"):
        captura.start(UDID)
    assert not captura.is_running()
    assert captura.summary()["error"] == "Desbloqueie o iPhone e tente de novo."


def test_filho_sem_pymobiledevice3_responde_em_json(monkeypatch, capsys):
    monkeypatch.setattr(ios_device_log, "is_available", lambda: False)
    assert ios_pcap.main(["capture", UDID, "--out", "x.pcapng"]) == 1
    assert '"error"' in capsys.readouterr().out
