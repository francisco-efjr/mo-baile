"""Monta pcapng sintetico para os testes, sem iPhone e sem biblioteca externa.

Imita o que o pymobiledevice3 grava a partir do `pcapd`: link Ethernet com o
cabecalho falso (`be ef` x6 + tipo IPv4, ate para IPv6) e o comentario
`PID: n, ProcName: x, EPID: n, EProcName: x, SVC: 0` em cada pacote.
"""

from __future__ import annotations

import ipaddress
import struct

FAKE_ETHERNET = b"\xbe\xef" * 6 + b"\x08\x00"


def _pad(data: bytes) -> bytes:
    return data + b"\x00" * ((4 - len(data) % 4) % 4)


def _opt(code: int, value: bytes, e: str) -> bytes:
    return struct.pack(e + "HH", code, len(value)) + _pad(value)


def _block(block_type: int, body: bytes, e: str) -> bytes:
    length = 12 + len(body)
    return struct.pack(e + "II", block_type, length) + body + struct.pack(e + "I", length)


def shb(e: str = "<") -> bytes:
    body = struct.pack(e + "IHHq", 0x1A2B3C4D, 1, 0, -1)
    return _block(0x0A0D0D0A, body, e)


def idb(e: str = "<", link_type: int = 1, tsresol: int | None = None) -> bytes:
    body = struct.pack(e + "HHI", link_type, 0, 0)
    if tsresol is not None:
        body += _opt(9, bytes([tsresol]), e) + _opt(0, b"", e)
    return _block(1, body, e)


def epb(frame: bytes, ts_us: int, comment: str | None = None, e: str = "<", iface: int = 0) -> bytes:
    body = struct.pack(e + "IIIII", iface, ts_us >> 32, ts_us & 0xFFFFFFFF, len(frame), len(frame))
    body += _pad(frame)
    if comment is not None:
        body += _opt(1, comment.encode(), e) + _opt(0, b"", e)
    return _block(6, body, e)


def comment(proc: str, pid: int = 321, eproc: str | None = None) -> str:
    return f"PID: {pid}, ProcName: {proc}, EPID: {pid}, EProcName: {eproc or proc}, SVC: 0"


def _ip(src: str, dst: str, proto: int, l4: bytes) -> bytes:
    s, d = ipaddress.ip_address(src), ipaddress.ip_address(dst)
    if s.version == 4:
        head = struct.pack(">BBHHHBBH", 0x45, 0, 20 + len(l4), 1, 0, 64, proto, 0) + s.packed + d.packed
        return head + l4
    return struct.pack(">IHBB", 0x60000000, len(l4), proto, 64) + s.packed + d.packed + l4


def tcp(src: str, sport: int, dst: str, dport: int, flags: int = 0x18, payload: bytes = b"") -> bytes:
    head = struct.pack(">HHIIBBHHH", sport, dport, 1, 1, 5 << 4, flags, 65535, 0, 0)
    return FAKE_ETHERNET + _ip(src, dst, 6, head + payload)


def udp(src: str, sport: int, dst: str, dport: int, payload: bytes) -> bytes:
    head = struct.pack(">HHHH", sport, dport, 8 + len(payload), 0)
    return FAKE_ETHERNET + _ip(src, dst, 17, head + payload)


def _qname(name: str) -> bytes:
    return b"".join(bytes([len(p)]) + p.encode() for p in name.split(".")) + b"\x00"


def dns_query(name: str, ident: int = 7) -> bytes:
    return struct.pack(">HHHHHH", ident, 0x0100, 1, 0, 0, 0) + _qname(name) + struct.pack(">HH", 1, 1)


def dns_response(name: str, ips: list[str], ident: int = 7) -> bytes:
    out = struct.pack(">HHHHHH", ident, 0x8180, 1, len(ips), 0, 0) + _qname(name) + struct.pack(">HH", 1, 1)
    for ip in ips:
        addr = ipaddress.ip_address(ip)
        rtype = 1 if addr.version == 4 else 28
        # Nome comprimido: ponteiro para a pergunta (offset 12).
        out += struct.pack(">HHHIH", 0xC00C, rtype, 1, 60, len(addr.packed)) + addr.packed
    return out


def client_hello(sni: str) -> bytes:
    nome = sni.encode()
    server_name = struct.pack(">HBH", len(nome) + 3, 0, len(nome)) + nome
    exts = struct.pack(">HH", 0x000A, 4) + b"\x00\x02\x00\x1d"  # outra extensao antes
    exts += struct.pack(">HH", 0, len(server_name)) + server_name
    hello = b"\x03\x03" + b"\x11" * 32 + b"\x00" + struct.pack(">H", 2) + b"\x13\x01" + b"\x01\x00"
    hello += struct.pack(">H", len(exts)) + exts
    hs = b"\x01" + len(hello).to_bytes(3, "big") + hello
    return b"\x16\x03\x01" + struct.pack(">H", len(hs)) + hs


def captura_app(e: str = "<") -> bytes:
    """DNS do mDNSResponder, depois TLS do app e uma conexao IPv6 encerrada."""
    t = 1_765_000_000_000_000
    phone, dns, api = "192.168.0.10", "192.168.0.1", "93.184.216.34"
    blocos = [
        shb(e), idb(e),
        epb(udp(phone, 5353, dns, 53, dns_query("api.exemplo.com")), t, comment("mDNSResponder", 90), e),
        epb(udp(dns, 53, phone, 5353, dns_response("api.exemplo.com", [api])), t + 1000,
            comment("mDNSResponder", 90), e),
        epb(tcp(phone, 50000, api, 443, flags=0x02), t + 2000, comment("MeuApp"), e),
        epb(tcp(api, 443, phone, 50000, flags=0x12), t + 3000, comment("MeuApp"), e),
        epb(tcp(phone, 50000, api, 443, payload=client_hello("api.exemplo.com")), t + 4000, comment("MeuApp"), e),
        epb(tcp(api, 443, phone, 50000, payload=b"\x16\x03\x03" + b"x" * 300), t + 5000, comment("MeuApp"), e),
        epb(tcp("2001:db8::10", 50001, "2001:db8::443", 443, flags=0x02), t + 6000, comment("Safari"), e),
        epb(tcp("2001:db8::10", 50001, "2001:db8::443", 443, payload=client_hello("v6.exemplo.com")),
            t + 7000, comment("Safari"), e),
        epb(tcp("2001:db8::10", 50001, "2001:db8::443", 443, flags=0x11), t + 8000, comment("Safari"), e),
        epb(tcp("2001:db8::443", 443, "2001:db8::10", 50001, flags=0x11), t + 9000, comment("Safari"), e),
    ]
    return b"".join(blocos)
