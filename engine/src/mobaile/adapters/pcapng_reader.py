"""
Leitor de pcapng e resumo de conexoes, em Python puro.
------------------------------------------------------
Codigo proprio (MIT), sem python-pcapng nem scapy: o motor so precisa de uma
fatia pequena do formato e nao pode depender de biblioteca GPL (ADR da rede do
iPhone por pcap). Le o que o `pcapd` do iPhone grava pelo pymobiledevice3:

- blocos SHB, IDB, EPB (e SPB/PB antigos), nas duas ordens de bytes;
- o comentario de cada pacote, `PID: 12, ProcName: App, EPID: 12,
  EProcName: App, SVC: 0`, que diz de qual processo do iPhone ele veio;
- Ethernet (o pcapd poe um cabecalho falso com tipo IPv4 ate em pacote IPv6,
  entao a versao vem do proprio IP), IP cru e loopback de 4 bytes.

De cada pacote tira hora, IPv4/IPv6, portas TCP/UDP, nomes consultados no DNS
(porta 53), o SNI do ClientHello do TLS e o tamanho. `ConnectionTable` junta
os pacotes em conexoes: host, SNI ou nome do DNS, porta, processo, primeira e
ultima vez vista, bytes de subida e de descida e numero de pacotes.

Leitura incremental: `PcapngReader.feed` recebe pedacos do arquivo enquanto o
filho ainda escreve; bloco cortado no fim fica guardado ate o resto chegar.
Conteudo HTTPS nao aparece: o pcap ve o TLS cifrado, so o nome do servidor.
"""

from __future__ import annotations

import ipaddress
import re
import struct
import time
from dataclasses import dataclass, field
from typing import Any

# ------------------------------------------------------------------ pcapng

SHB = 0x0A0D0D0A
IDB = 0x00000001
PB_OBSOLETO = 0x00000002
SPB = 0x00000003
EPB = 0x00000006
BYTE_ORDER_MAGIC = 0x1A2B3C4D

# Bloco maior que isto e arquivo corrompido, nao pacote: o pcapd corta em 64 KB.
MAX_BLOCK = 16 * 1024 * 1024

LINKTYPE_NULL = 0
LINKTYPE_ETHERNET = 1
LINKTYPE_RAW = 101
LINKTYPE_LOOP = 108
LINKTYPE_IPV4 = 228
LINKTYPE_IPV6 = 229

OPT_COMMENT = 1
OPT_IF_TSRESOL = 9
OPT_IF_TSOFFSET = 14


class PcapngError(ValueError):
    """Arquivo que nao e pcapng ou que se corrompeu no meio."""


@dataclass
class _Interface:
    link_type: int
    ts_divisor: float = 1_000_000.0  # microssegundos, o padrao do formato
    ts_offset: int = 0


@dataclass
class RawPacket:
    timestamp: float
    link_type: int
    data: bytes
    orig_len: int
    comment: str = ""


def _options(buf: bytes, endian: str) -> list[tuple[int, bytes]]:
    """Opcoes `codigo, tamanho, valor` alinhadas em 4 bytes, ate o `opt_endofopt`."""
    out: list[tuple[int, bytes]] = []
    pos = 0
    while pos + 4 <= len(buf):
        code, length = struct.unpack_from(endian + "HH", buf, pos)
        pos += 4
        if code == 0:
            break
        out.append((code, bytes(buf[pos : pos + length])))
        pos += (length + 3) & ~3
    return out


class PcapngReader:
    """Le blocos de um pcapng que chega aos pedacos.

    `feed(bytes)` devolve os pacotes completos; o que sobrar de um bloco ainda
    sendo escrito fica no buffer. `pending_bytes` diz quanto esta esperando.
    Arquivo corrompido levanta `PcapngError` uma vez e para de ler.
    """

    def __init__(self) -> None:
        self._buf = bytearray()
        self._endian: str | None = None
        self._interfaces: list[_Interface] = []
        self.blocks = 0
        self.broken: str | None = None

    @property
    def pending_bytes(self) -> int:
        return len(self._buf)

    def feed(self, chunk: bytes) -> list[RawPacket]:
        if self.broken:
            return []
        self._buf += chunk
        packets: list[RawPacket] = []
        pos = 0
        try:
            while True:
                consumed = self._next_block(pos, packets)
                if consumed == 0:
                    break
                pos += consumed
        except PcapngError as exc:
            self.broken = str(exc)
            self._buf.clear()
            raise
        finally:
            if not self.broken:
                del self._buf[:pos]
        return packets

    def _next_block(self, pos: int, packets: list[RawPacket]) -> int:
        buf = self._buf
        if len(buf) - pos < 12:
            return 0
        (raw_type,) = struct.unpack_from("<I", buf, pos)
        if raw_type == SHB:
            (magic,) = struct.unpack_from("<I", buf, pos + 8)
            if magic == BYTE_ORDER_MAGIC:
                self._endian = "<"
            elif magic == struct.unpack("<I", struct.pack(">I", BYTE_ORDER_MAGIC))[0]:
                self._endian = ">"
            else:
                raise PcapngError("Cabecalho de secao sem a marca de ordem de bytes.")
        elif self._endian is None:
            raise PcapngError("O arquivo nao comeca com um cabecalho de secao pcapng.")
        endian = self._endian
        block_type, length = struct.unpack_from(endian + "II", buf, pos)
        if length < 12 or length % 4 or length > MAX_BLOCK:
            raise PcapngError(f"Bloco com tamanho invalido ({length} bytes).")
        if len(buf) - pos < length:
            return 0  # bloco ainda sendo escrito
        (trailer,) = struct.unpack_from(endian + "I", buf, pos + length - 4)
        if trailer != length:
            raise PcapngError("Bloco com tamanho final diferente do inicial.")
        body = bytes(buf[pos + 8 : pos + length - 4])
        self.blocks += 1
        if block_type == SHB:
            self._interfaces = []  # cada secao numera as interfaces de novo
        elif block_type == IDB:
            self._interfaces.append(self._interface(body, endian))
        elif block_type == EPB:
            packet = self._epb(body, endian)
            if packet:
                packets.append(packet)
        elif block_type == SPB:
            packet = self._spb(body, endian)
            if packet:
                packets.append(packet)
        elif block_type == PB_OBSOLETO:
            packet = self._pb(body, endian)
            if packet:
                packets.append(packet)
        # Outros blocos (estatistica, resolucao de nomes, customizados): pula.
        return length

    @staticmethod
    def _interface(body: bytes, endian: str) -> _Interface:
        link_type = struct.unpack_from(endian + "H", body, 0)[0] if len(body) >= 8 else LINKTYPE_ETHERNET
        iface = _Interface(link_type)
        for code, value in _options(body[8:], endian):
            if code == OPT_IF_TSRESOL and value:
                res = value[0]
                iface.ts_divisor = float(2 ** (res & 0x7F)) if res & 0x80 else float(10**res)
            elif code == OPT_IF_TSOFFSET and len(value) >= 8:
                iface.ts_offset = struct.unpack(endian + "q", value[:8])[0]
        return iface

    def _iface(self, index: int) -> _Interface:
        if 0 <= index < len(self._interfaces):
            return self._interfaces[index]
        return _Interface(LINKTYPE_ETHERNET)

    def _stamp(self, iface: _Interface, high: int, low: int) -> float:
        return ((high << 32) | low) / iface.ts_divisor + iface.ts_offset

    def _epb(self, body: bytes, endian: str) -> RawPacket | None:
        if len(body) < 20:
            return None
        index, high, low, caplen, origlen = struct.unpack_from(endian + "IIIII", body, 0)
        caplen = min(caplen, len(body) - 20)
        data = body[20 : 20 + caplen]
        opts = body[20 + ((caplen + 3) & ~3) :]
        iface = self._iface(index)
        return RawPacket(self._stamp(iface, high, low), iface.link_type, data, origlen, _comment(opts, endian))

    def _spb(self, body: bytes, endian: str) -> RawPacket | None:
        if len(body) < 4:
            return None
        (origlen,) = struct.unpack_from(endian + "I", body, 0)
        iface = self._iface(0)
        return RawPacket(0.0, iface.link_type, body[4 : 4 + min(origlen, len(body) - 4)], origlen)

    def _pb(self, body: bytes, endian: str) -> RawPacket | None:
        if len(body) < 20:
            return None
        index, _drops, high, low, caplen, origlen = struct.unpack_from(endian + "HHIIII", body, 0)
        caplen = min(caplen, len(body) - 20)
        iface = self._iface(index)
        opts = body[20 + ((caplen + 3) & ~3) :]
        return RawPacket(self._stamp(iface, high, low), iface.link_type, body[20 : 20 + caplen], origlen,
                         _comment(opts, endian))


def _comment(opts: bytes, endian: str) -> str:
    for code, value in _options(opts, endian):
        if code == OPT_COMMENT:
            return value.decode("utf-8", errors="replace").rstrip("\x00")
    return ""


# ------------------------------------------------------------- metadados

_COMMENT_FIELDS = {
    "pid": re.compile(r"(?<![A-Za-z])PID:\s*(\d+)"),
    "process": re.compile(r"(?<![A-Za-z])ProcName:\s*([^,]*)"),
    "epid": re.compile(r"EPID:\s*(\d+)"),
    "eprocess": re.compile(r"EProcName:\s*([^,]*)"),
}


def parse_process_comment(comment: str) -> dict[str, Any]:
    """`PID: 1, ProcName: App, EPID: 1, EProcName: App, SVC: 0` -> campos.

    O pymobiledevice3 escreve esse comentario em cada pacote. Campo que falta
    vira vazio; texto que nao e desse formato devolve tudo vazio.
    """
    out: dict[str, Any] = {"pid": None, "process": "", "epid": None, "eprocess": ""}
    for key, pattern in _COMMENT_FIELDS.items():
        m = pattern.search(comment or "")
        if not m:
            continue
        value = m.group(1).strip()
        out[key] = int(value) if key in ("pid", "epid") else value
    return out


# ------------------------------------------------------------------ IP

@dataclass
class Decoded:
    timestamp: float
    src: str
    dst: str
    sport: int
    dport: int
    transport: str  # "TCP" ou "UDP"
    length: int  # bytes do pacote IP
    payload: bytes = b""
    tcp_flags: int = 0
    pid: int | None = None
    process: str = ""
    eprocess: str = ""


TCP_FIN, TCP_SYN, TCP_RST, TCP_ACK = 0x01, 0x02, 0x04, 0x10
_IPV6_EXT = {0, 43, 60, 51}  # hop-by-hop, roteamento, destino, AH (o fragmento e tratado a parte)


def _plausible_ip(data: bytes, offset: int) -> bool:
    if len(data) <= offset:
        return False
    version = data[offset] >> 4
    if version == 4:
        return len(data) - offset >= 20 and (data[offset] & 0x0F) >= 5
    return version == 6 and len(data) - offset >= 40


def _ip_offset(link_type: int, data: bytes) -> int | None:
    if link_type in (LINKTYPE_RAW, LINKTYPE_IPV4, LINKTYPE_IPV6):
        return 0 if _plausible_ip(data, 0) else None
    if link_type in (LINKTYPE_NULL, LINKTYPE_LOOP):
        return 4 if _plausible_ip(data, 4) else None
    if link_type != LINKTYPE_ETHERNET:
        return None
    if len(data) >= 14:
        ethertype = struct.unpack_from(">H", data, 12)[0]
        offset = 14
        if ethertype == 0x8100 and len(data) >= 18:  # VLAN
            ethertype = struct.unpack_from(">H", data, 16)[0]
            offset = 18
        # O cabecalho falso do pcapd diz IPv4 ate para IPv6: vale a versao do IP.
        if ethertype in (0x0800, 0x86DD) and _plausible_ip(data, offset):
            return offset
    # Interface sem camada de enlace (lo0, utun) gravada como Ethernet.
    for offset in (4, 0):
        if _plausible_ip(data, offset):
            return offset
    return None


def decode_packet(packet: RawPacket) -> Decoded | None:
    """Pacote TCP ou UDP sobre IPv4/IPv6. Outro protocolo devolve `None`."""
    off = _ip_offset(packet.link_type, packet.data)
    if off is None:
        return None
    data = packet.data
    try:
        if data[off] >> 4 == 4:
            ihl = (data[off] & 0x0F) * 4
            total = struct.unpack_from(">H", data, off + 2)[0]
            frag = struct.unpack_from(">H", data, off + 6)[0] & 0x1FFF
            proto = data[off + 9]
            src = str(ipaddress.IPv4Address(data[off + 12 : off + 16]))
            dst = str(ipaddress.IPv4Address(data[off + 16 : off + 20]))
            if frag:
                return None  # fragmento sem cabecalho de transporte
            l4 = off + ihl
            end = off + total if total else len(data)
        else:
            payload_len = struct.unpack_from(">H", data, off + 4)[0]
            proto = data[off + 6]
            src = str(ipaddress.IPv6Address(data[off + 8 : off + 24]))
            dst = str(ipaddress.IPv6Address(data[off + 24 : off + 40]))
            total = 40 + payload_len
            end = off + total
            l4 = off + 40
            for _ in range(8):
                if proto in _IPV6_EXT:
                    nxt = data[l4]
                    size = (data[l4 + 1] + 2) * 4 if proto == 51 else (data[l4 + 1] + 1) * 8
                    proto, l4 = nxt, l4 + size
                elif proto == 44:  # fragmento
                    if struct.unpack_from(">H", data, l4 + 2)[0] & 0xFFF8:
                        return None
                    proto, l4 = data[l4], l4 + 8
                else:
                    break
        end = min(end, len(data))
        length = total or (len(data) - off)
        meta = parse_process_comment(packet.comment)
        # O cabecalho de transporte precisa caber no pacote IP, nao so no
        # quadro: o Ethernet completa quadro curto com bytes de enchimento.
        if proto == 6:
            if l4 + 20 > end:
                return None
            sport, dport = struct.unpack_from(">HH", data, l4)
            doff = (data[l4 + 12] >> 4) * 4
            if doff < 20:
                return None
            flags = data[l4 + 13]
            payload = bytes(data[l4 + doff : end]) if l4 + doff <= end else b""
            transport = "TCP"
        elif proto == 17:
            if l4 + 8 > end:
                return None
            sport, dport, ulen = struct.unpack_from(">HHH", data, l4)
            payload = bytes(data[l4 + 8 : min(end, l4 + ulen) if ulen >= 8 else end])
            flags = 0
            transport = "UDP"
        else:
            return None
    except (IndexError, struct.error, ValueError):
        return None  # pacote cortado pelo snaplen ou malformado
    return Decoded(packet.timestamp, src, dst, sport, dport, transport, length, payload, flags,
                   meta["pid"], meta["process"], meta["eprocess"])


# ------------------------------------------------------------------ DNS

def _dns_name(msg: bytes, pos: int) -> tuple[str, int]:
    """Nome com compressao; devolve o nome e onde a leitura continua."""
    labels: list[str] = []
    jumps = 0
    end = None
    while True:
        size = msg[pos]
        if size == 0:
            pos += 1
            break
        if size & 0xC0 == 0xC0:
            if end is None:
                end = pos + 2
            pos = ((size & 0x3F) << 8) | msg[pos + 1]
            jumps += 1
            if jumps > 16:
                raise ValueError("loop de compressao no DNS")
            continue
        labels.append(msg[pos + 1 : pos + 1 + size].decode("ascii", errors="replace"))
        pos += 1 + size
        if len(labels) > 64:
            raise ValueError("nome DNS longo demais")
    return ".".join(labels), (end if end is not None else pos)


@dataclass
class DnsMessage:
    is_response: bool
    questions: list[str]
    answers: list[tuple[str, str]]  # (nome perguntado, IP)


def parse_dns(payload: bytes) -> DnsMessage | None:
    """Perguntas e respostas A/AAAA de uma mensagem DNS em UDP.

    Mensagem cortada devolve o que deu para ler; sem pergunta nenhuma, `None`.
    """
    questions: list[str] = []
    answers: list[tuple[str, str]] = []
    is_response = False
    try:
        _ident, flags, qd, an = struct.unpack_from(">HHHH", payload, 0)
        is_response = bool(flags & 0x8000)
        pos = 12
        for _ in range(min(qd, 16)):
            name, pos = _dns_name(payload, pos)
            pos += 4
            questions.append(name.lower())
        if is_response:
            asked = questions[0] if questions else ""
            for _ in range(min(an, 64)):
                _name, pos = _dns_name(payload, pos)
                rtype, _cls, _ttl, rdlen = struct.unpack_from(">HHIH", payload, pos)
                pos += 10
                rdata = payload[pos : pos + rdlen]
                pos += rdlen
                if rtype == 1 and len(rdata) == 4:
                    answers.append((asked, str(ipaddress.IPv4Address(rdata))))
                elif rtype == 28 and len(rdata) == 16:
                    answers.append((asked, str(ipaddress.IPv6Address(rdata))))
    except (IndexError, struct.error, ValueError):
        if not questions:
            return None
    return DnsMessage(is_response, questions, answers)


# ------------------------------------------------------------------ TLS

def parse_tls_sni(payload: bytes) -> str | None:
    """Nome do servidor (SNI) do ClientHello, se estiver neste segmento."""
    try:
        if len(payload) < 6 or payload[0] != 0x16 or payload[1] != 0x03 or payload[5] != 0x01:
            return None
        pos = 9 + 2 + 32  # registro (5) + handshake (4) + versao + random
        pos += 1 + payload[pos]  # session id
        pos += 2 + struct.unpack_from(">H", payload, pos)[0]  # cipher suites
        pos += 1 + payload[pos]  # compressao
        ext_end = pos + 2 + struct.unpack_from(">H", payload, pos)[0]
        pos += 2
        while pos + 4 <= min(ext_end, len(payload)):
            ext_type, ext_len = struct.unpack_from(">HH", payload, pos)
            pos += 4
            if ext_type == 0:
                if ext_len < 2:
                    return None
                inner = pos + 2
                # A lista nao passa do fim da propria extensao, das extensoes
                # nem do segmento: senao leria a extensao seguinte como nome.
                list_end = min(inner + struct.unpack_from(">H", payload, pos)[0], pos + ext_len, ext_end,
                               len(payload))
                while inner + 3 <= list_end:
                    name_type, name_len = payload[inner], struct.unpack_from(">H", payload, inner + 1)[0]
                    if inner + 3 + name_len > list_end:
                        return None
                    name = payload[inner + 3 : inner + 3 + name_len]
                    if name_type == 0 and len(name) == name_len and name_len:
                        return name.decode("ascii", errors="replace").lower()
                    inner += 3 + name_len
                return None
            pos += ext_len
    except (IndexError, struct.error):
        return None
    return None


# ------------------------------------------------------------- conexoes

WELL_KNOWN = {53, 80, 123, 443, 853, 993, 5223, 8080, 8443}


@dataclass
class Connection:
    id: int
    transport: str
    client: tuple[str, int]
    server: tuple[str, int]
    first_seen: float
    last_seen: float
    process: str = ""
    pid: int | None = None
    sni: str | None = None
    tls: bool = False
    bytes_up: int = 0
    bytes_down: int = 0
    packets: int = 0
    payload_bytes: int = 0
    syn: bool = False
    fin_up: bool = False
    fin_down: bool = False
    reset: bool = False
    first_payload_up_seen: bool = False
    touched_at: float = 0.0
    emitted: bool = False

    @property
    def closed(self) -> bool:
        return self.reset or (self.fin_up and self.fin_down)

    @property
    def kind(self) -> str:
        if self.transport == "UDP" and 53 in (self.server[1], self.client[1]):
            return "DNS"
        if self.tls:
            return "TLS"
        if self.transport == "UDP" and self.server[1] == 443:
            return "QUIC"
        return ""


@dataclass
class DnsName:
    name: str
    first_seen: float
    last_seen: float
    count: int = 0
    answers: list[str] = field(default_factory=list)
    process: str = ""


class ConnectionTable:
    """Junta pacotes decodificados em conexoes e nomes de DNS.

    `process_filter` (nome ou PID, sem diferenciar maiusculas) restringe as
    conexoes resumidas, mas o DNS continua sendo lido de todos: quem pergunta
    ao DNS no iOS e o `mDNSResponder`, e sem ele as conexoes ficariam sem nome.
    """

    MAX_CONNECTIONS = 5000
    MAX_DNS = 2000

    def __init__(self, process_filter: str | None = None) -> None:
        self.process_filter = (process_filter or "").strip().lower() or None
        self._conns: dict[tuple, Connection] = {}
        self._finished: list[Connection] = []
        self._dns: dict[str, DnsName] = {}
        self._ip_names: dict[str, str] = {}
        self._next_id = 0
        self.packets = 0
        self.bytes = 0
        self.ignored = 0

    # ---------------------------------------------------------- entrada

    def add(self, pkt: Decoded, now: float | None = None) -> None:
        now = time.time() if now is None else now
        self.packets += 1
        self.bytes += pkt.length
        if pkt.transport == "UDP" and 53 in (pkt.sport, pkt.dport):
            self._add_dns(pkt)
        a, b = (pkt.src, pkt.sport), (pkt.dst, pkt.dport)
        key = (pkt.transport, *sorted((a, b)))
        conn = self._conns.get(key)
        if conn is None:
            client, server = self._roles(pkt, a, b)
            self._next_id += 1
            conn = Connection(self._next_id, pkt.transport, client, server, pkt.timestamp, pkt.timestamp)
            self._conns[key] = conn
            if len(self._conns) > self.MAX_CONNECTIONS:
                oldest = min(self._conns, key=lambda k: self._conns[k].touched_at)
                self._finished.append(self._conns.pop(oldest))
        up = a == conn.client
        conn.packets += 1
        conn.touched_at = now
        conn.first_seen = min(conn.first_seen, pkt.timestamp) if pkt.timestamp else conn.first_seen
        conn.last_seen = max(conn.last_seen, pkt.timestamp)
        conn.payload_bytes += len(pkt.payload)
        if up:
            conn.bytes_up += pkt.length
        else:
            conn.bytes_down += pkt.length
        name = pkt.eprocess or pkt.process
        if name and not conn.process:
            conn.process = name
            conn.pid = pkt.pid
        if pkt.transport == "TCP":
            flags = pkt.tcp_flags
            if flags & TCP_SYN:
                conn.syn = True
            if flags & TCP_RST:
                conn.reset = True
            if flags & TCP_FIN:
                if up:
                    conn.fin_up = True
                else:
                    conn.fin_down = True
            if up and pkt.payload and not conn.first_payload_up_seen:
                conn.first_payload_up_seen = True
                if pkt.payload[0] == 0x16:
                    conn.tls = True
                    conn.sni = parse_tls_sni(pkt.payload)

    @staticmethod
    def _roles(pkt: Decoded, a: tuple[str, int], b: tuple[str, int]) -> tuple[tuple[str, int], tuple[str, int]]:
        """Quem abriu a conexao (cliente) e quem atende (servidor)."""
        if pkt.transport == "TCP" and pkt.tcp_flags & TCP_SYN:
            return (b, a) if pkt.tcp_flags & TCP_ACK else (a, b)
        a_known, b_known = a[1] in WELL_KNOWN or a[1] < 1024, b[1] in WELL_KNOWN or b[1] < 1024
        if a_known and not b_known:
            return b, a
        return a, b

    def _add_dns(self, pkt: Decoded) -> None:
        msg = parse_dns(pkt.payload)
        if msg is None:
            return
        process = pkt.eprocess or pkt.process
        if not msg.is_response:
            for name in msg.questions:
                item = self._dns.get(name)
                if item is None:
                    if len(self._dns) >= self.MAX_DNS:
                        continue
                    item = self._dns[name] = DnsName(name, pkt.timestamp, pkt.timestamp)
                item.count += 1
                item.last_seen = max(item.last_seen, pkt.timestamp)
                item.process = item.process or process
            return
        for name, ip in msg.answers:
            self._ip_names[ip] = name
            item = self._dns.get(name)
            if item is None and len(self._dns) < self.MAX_DNS:
                item = self._dns[name] = DnsName(name, pkt.timestamp, pkt.timestamp, count=0)
            if item is not None and ip not in item.answers and len(item.answers) < 16:
                item.answers.append(ip)

    # ---------------------------------------------------------- saida

    def _matches(self, conn: Connection) -> bool:
        if not self.process_filter:
            return True
        return self.process_filter in (conn.process.lower(), str(conn.pid))

    @staticmethod
    def _meaningful(conn: Connection) -> bool:
        # ACK ou FIN atrasado de conexao ja encerrada nao vira conexao nova.
        return conn.syn or conn.payload_bytes > 0

    def take_finished(self, now: float | None = None, idle_s: float = 60.0, closed_grace_s: float = 2.0,
                      everything: bool = False) -> list[Connection]:
        """Conexoes encerradas (ou paradas ha `idle_s`) ainda nao entregues.

        Cada uma sai uma vez so. `everything` entrega todas, para o fim da captura.
        """
        now = time.time() if now is None else now
        out: list[Connection] = []
        for key, conn in list(self._conns.items()):
            idle = now - conn.touched_at
            if everything or (conn.closed and idle >= closed_grace_s) or idle >= idle_s:
                self._finished.append(self._conns.pop(key))
        for conn in self._finished:
            if not conn.emitted and self._meaningful(conn) and self._matches(conn) and conn.kind != "DNS":
                conn.emitted = True
                out.append(conn)
        if len(self._finished) > self.MAX_CONNECTIONS:
            del self._finished[: len(self._finished) - self.MAX_CONNECTIONS]
        return out

    def host_of(self, conn: Connection) -> str:
        return conn.sni or self._ip_names.get(conn.server[0]) or conn.server[0]

    def connection_dict(self, conn: Connection) -> dict[str, Any]:
        return {
            "id": conn.id,
            "transport": conn.transport,
            "kind": conn.kind,
            "host": self.host_of(conn),
            "sni": conn.sni,
            "dns_name": self._ip_names.get(conn.server[0]),
            "ip": conn.server[0],
            "port": conn.server[1],
            "local_ip": conn.client[0],
            "local_port": conn.client[1],
            "process": conn.process,
            "pid": conn.pid,
            "first_seen": conn.first_seen,
            "last_seen": conn.last_seen,
            "bytes_up": conn.bytes_up,
            "bytes_down": conn.bytes_down,
            "packets": conn.packets,
            "closed": conn.closed,
        }

    def connections(self, limit: int = 500) -> list[dict[str, Any]]:
        # As consultas ao DNS ficam em `dns()`, nao como conexao.
        todas = [c for c in [*self._finished, *self._conns.values()]
                 if self._meaningful(c) and self._matches(c) and c.kind != "DNS"]
        todas.sort(key=lambda c: c.last_seen, reverse=True)
        return [self.connection_dict(c) for c in todas[:limit]]

    def dns(self, limit: int = 500) -> list[dict[str, Any]]:
        nomes = sorted(self._dns.values(), key=lambda d: d.last_seen, reverse=True)
        return [
            {"name": d.name, "count": d.count, "answers": list(d.answers), "process": d.process,
             "first_seen": d.first_seen, "last_seen": d.last_seen}
            for d in nomes[:limit]
        ]
