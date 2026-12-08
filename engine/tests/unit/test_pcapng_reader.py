"""Leitor de pcapng proprio e resumo de conexoes (rede do iPhone por pcap)."""

from __future__ import annotations

import pcapng_sintetico as sint
import pytest

from mobaile.adapters.pcapng_reader import (
    ConnectionTable,
    PcapngError,
    PcapngReader,
    decode_packet,
    parse_dns,
    parse_process_comment,
    parse_tls_sni,
)


def _tabela(dados: bytes, filtro: str | None = None) -> ConnectionTable:
    tabela = ConnectionTable(process_filter=filtro)
    for pacote in PcapngReader().feed(dados):
        decoded = decode_packet(pacote)
        if decoded:
            tabela.add(decoded, now=100.0)
    return tabela


@pytest.mark.parametrize("ordem", ["<", ">"])
def test_le_pacotes_nas_duas_ordens_de_bytes(ordem):
    pacotes = PcapngReader().feed(sint.captura_app(ordem))
    assert len(pacotes) == 10
    assert pacotes[0].timestamp == pytest.approx(1_765_000_000.0)
    assert pacotes[2].comment.startswith("PID: 321, ProcName: MeuApp")
    decoded = decode_packet(pacotes[2])
    assert (decoded.src, decoded.sport, decoded.dst, decoded.dport) == ("192.168.0.10", 50000, "93.184.216.34", 443)
    assert decoded.process == "MeuApp" and decoded.pid == 321


def test_resumo_junta_dns_sni_processo_e_bytes():
    tabela = _tabela(sint.captura_app())
    conexoes = {c["host"]: c for c in tabela.connections()}
    api = conexoes["api.exemplo.com"]
    assert api["sni"] == "api.exemplo.com"
    assert api["dns_name"] == "api.exemplo.com"
    assert (api["ip"], api["port"], api["transport"], api["kind"]) == ("93.184.216.34", 443, "TCP", "TLS")
    assert api["process"] == "MeuApp"
    assert api["packets"] == 4
    assert api["bytes_up"] > 0 and api["bytes_down"] > api["bytes_up"] - 200
    dns = {d["name"]: d for d in tabela.dns()}
    assert dns["api.exemplo.com"]["answers"] == ["93.184.216.34"]
    assert dns["api.exemplo.com"]["process"] == "mDNSResponder"


def test_ipv6_e_fim_da_conexao():
    tabela = _tabela(sint.captura_app())
    v6 = next(c for c in tabela.connections() if c["sni"] == "v6.exemplo.com")
    assert v6["ip"] == "2001:db8::443" and v6["closed"] is True and v6["process"] == "Safari"
    prontas = tabela.take_finished(now=105.0, idle_s=60.0)
    assert [c.sni for c in prontas] == ["v6.exemplo.com"]
    assert tabela.take_finished(now=105.0) == []  # cada conexao sai uma vez
    resto = tabela.take_finished(now=105.0, everything=True)
    assert [tabela.host_of(c) for c in resto] == ["api.exemplo.com"]  # a do DNS nao vira evento


def test_filtro_de_processo_mantem_o_nome_do_dns():
    tabela = _tabela(sint.captura_app(), filtro="meuapp")
    hosts = [c["host"] for c in tabela.connections()]
    assert hosts == ["api.exemplo.com"]
    assert tabela.connections()[0]["dns_name"] == "api.exemplo.com"


def test_bloco_cortado_espera_o_resto():
    dados = sint.captura_app()
    leitor = PcapngReader()
    corte = len(dados) - 30
    primeiros = leitor.feed(dados[:corte])
    assert len(primeiros) == 9 and leitor.pending_bytes > 0
    resto = leitor.feed(dados[corte:])
    assert len(resto) == 1 and leitor.pending_bytes == 0


def test_byte_a_byte_da_o_mesmo_resultado():
    dados = sint.captura_app(">")
    leitor = PcapngReader()
    total = sum(len(leitor.feed(dados[i : i + 7])) for i in range(0, len(dados), 7))
    assert total == 10


def test_arquivo_que_nao_e_pcapng_e_recusado_uma_vez():
    leitor = PcapngReader()
    with pytest.raises(PcapngError):
        leitor.feed(b"\xd4\xc3\xb2\xa1" + b"\x00" * 40)  # pcap classico
    assert leitor.broken
    assert leitor.feed(sint.captura_app()) == []


def test_tamanho_final_diferente_e_corrompido():
    dados = bytearray(sint.shb() + sint.idb())
    dados[-1] ^= 0xFF
    with pytest.raises(PcapngError):
        PcapngReader().feed(bytes(dados))


def test_resolucao_de_tempo_do_idb():
    dados = sint.shb() + sint.idb(tsresol=9) + sint.epb(sint.udp("10.0.0.1", 1, "10.0.0.2", 2, b"x"), 2_500_000_000)
    (pacote,) = PcapngReader().feed(dados)
    assert pacote.timestamp == pytest.approx(2.5)


def test_sni_de_client_hello_e_nada_para_lixo():
    assert parse_tls_sni(sint.client_hello("Loja.Exemplo.com.br")) == "loja.exemplo.com.br"
    assert parse_tls_sni(sint.client_hello("x.com")[:40]) is None  # cortado antes das extensoes
    assert parse_tls_sni(b"GET / HTTP/1.1\r\n") is None
    assert parse_tls_sni(b"") is None


def test_dns_pergunta_resposta_ipv6_e_mensagem_cortada():
    pergunta = parse_dns(sint.dns_query("Exemplo.com"))
    assert pergunta.is_response is False and pergunta.questions == ["exemplo.com"]
    resposta = parse_dns(sint.dns_response("exemplo.com", ["1.2.3.4", "2001:db8::1"]))
    assert resposta.answers == [("exemplo.com", "1.2.3.4"), ("exemplo.com", "2001:db8::1")]
    cortada = parse_dns(sint.dns_response("exemplo.com", ["1.2.3.4"])[:-3])
    assert cortada.questions == ["exemplo.com"] and cortada.answers == []
    assert parse_dns(b"\x00\x01") is None


def test_ponteiro_em_loop_no_dns_nao_trava():
    msg = bytes.fromhex("000781800001000000000000") + b"\xc0\x0c"
    assert parse_dns(msg) is None


def test_comentario_do_pcapd():
    meta = parse_process_comment("PID: 55, ProcName: nsurlsessiond, EPID: 77, EProcName: MeuApp, SVC: 0")
    assert meta == {"pid": 55, "process": "nsurlsessiond", "epid": 77, "eprocess": "MeuApp"}
    assert parse_process_comment("")["process"] == ""


def test_processo_efetivo_vence_o_daemon():
    t = 1_000_000
    dados = sint.shb() + sint.idb() + sint.epb(
        sint.tcp("10.0.0.2", 51000, "10.0.0.9", 443, payload=sint.client_hello("bg.exemplo.com")), t,
        sint.comment("nsurlsessiond", eproc="MeuApp"))
    (conexao,) = _tabela(dados).connections()
    assert conexao["process"] == "MeuApp"


def test_ack_atrasado_nao_vira_conexao():
    dados = sint.shb() + sint.idb() + sint.epb(sint.tcp("10.0.0.2", 51000, "10.0.0.9", 443, flags=0x10), 1)
    tabela = _tabela(dados)
    assert tabela.connections() == [] and tabela.take_finished(everything=True) == []


def test_link_cru_e_loopback():
    corpo = sint.udp("10.0.0.1", 1000, "10.0.0.2", 2000, b"oi")[14:]
    for link, prefixo in ((101, b""), (0, b"\x02\x00\x00\x00")):
        dados = sint.shb() + sint.idb(link_type=link) + sint.epb(prefixo + corpo, 1)
        (pacote,) = PcapngReader().feed(dados)
        decoded = decode_packet(pacote)
        assert (decoded.transport, decoded.dport, decoded.payload) == ("UDP", 2000, b"oi")
