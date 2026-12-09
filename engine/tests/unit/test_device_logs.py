"""Logs do aparelho (3.34.0): tradutores, filtro, anel, lotes, arquivos e RPC com filhos falsos."""

from __future__ import annotations

import io
import json
import os
import shutil
import sys
import tempfile
import textwrap
import time
import unittest
from datetime import datetime
from pathlib import Path
from unittest import mock

from mobaile.adapters import android_devlog, devlog_proc, ios_devlog
from mobaile.domain.errors import AdapterError, DeviceNotReadyError, InvalidInputError
from mobaile.services import device_logs
from mobaile.services.device_logs import DeviceLogService, LogFilter

UDID = "00008020-001549180128402E"
AGORA = datetime(2026, 12, 9, 12, 0, 0)

LOGCAT = [
    "12-09 10:11:12.345  1234  5678 I ActivityManager: Start proc 4321:com.exemplo.app/u0a123 for activity",
    "12-09 10:11:12.400  4321  4321 W System.err: java.lang.Exception: boom",
    "12-09 10:11:12.401  2222  2222 F libc    : Fatal signal 11 (SIGSEGV), code 1, fault addr 0x0",
    "12-09 10:11:12.402   567   590 D chatty  : uid=1000(system) Binder:567_2 expire 3 lines",
    "12-09 10:11:12.403   567   590 V WindowManager: Relayout Window{a1b2 u0 StatusBar}",
    "12-09 10:11:12.404  4321  4400 E AndroidRuntime: FATAL EXCEPTION: main",
    "12-09 10:11:12.405  4321  4400 A DEBUG   : Abort message: 'assert'",
]


def _entry(**kw):
    base = ios_devlog.make_entry(time_s="2026-12-09 10:00:00.000", pid=10, tid=11, process="SpringBoard",
                                 level="notice", subsystem="com.apple.springboard", category="app",
                                 message="Ola mundo")
    base.update(kw)
    return base


def _servico(**kw):
    notas: list[tuple[str, dict]] = []
    svc = DeviceLogService(lambda m, p: notas.append((m, p)), adb_path=lambda: "adb",
                           adb_run=kw.pop("adb_run", lambda a, t: (1, b"", b"")), **kw)
    return svc, notas


def _script(pasta: Path, nome: str, corpo: str) -> list[str]:
    arquivo = pasta / nome
    arquivo.write_text(textwrap.dedent(corpo), encoding="utf-8")
    return [sys.executable, str(arquivo)]


def _espera(cond, prazo=10.0):
    fim = time.monotonic() + prazo
    while time.monotonic() < fim:
        if cond():
            return True
        time.sleep(0.05)
    return False


class TestTradutores(unittest.TestCase):
    def test_linha_do_filho_ios(self):
        self.assertEqual(ios_devlog.parse_child_line('{"status": "ready"}'), ("ready", None))
        self.assertEqual(ios_devlog.parse_child_line('{"error": "Desbloqueie o iPhone."}'),
                         ("error", "Desbloqueie o iPhone."))
        kind, e = ios_devlog.parse_child_line(json.dumps({
            "time": "2026-12-09 10:11:12.345", "pid": 58, "tid": 900, "process": "SpringBoard",
            "level": "error", "subsystem": "com.apple.x", "category": "ui", "message": "falhou"}))
        self.assertEqual(kind, "entry")
        self.assertEqual((e["pid"], e["tid"], e["level"], e["tag"]), (58, 900, "error", None))
        self.assertIsNone(ios_devlog.parse_child_line("Traceback (most recent call last):"))
        self.assertIsNone(ios_devlog.parse_child_line("{quebrado"))

    def test_niveis_ios(self):
        esperado = {0: "notice", 1: "info", 2: "debug", 3: "notice", 0x10: "error", 0x11: "fault"}
        for bruto, nivel in esperado.items():
            self.assertEqual(ios_devlog.ios_level(bruto), nivel)
        self.assertEqual(ios_devlog.ios_level(99), "notice")
        self.assertEqual(ios_devlog.ios_level(None), "notice")

    def test_hora_sem_fuso(self):
        self.assertEqual(ios_devlog.format_time(datetime(2026, 1, 2, 3, 4, 5, 678901)), "2026-01-02 03:04:05.678")

    def test_threadtime_android(self):
        entradas = [android_devlog.parse_threadtime(linha, AGORA) for linha in LOGCAT]
        self.assertEqual([e["level"] for e in entradas],
                         ["info", "warning", "fault", "debug", "debug", "error", "fault"])
        primeiro = entradas[0]
        self.assertEqual(primeiro["time"], "2026-12-09 10:11:12.345")
        self.assertEqual((primeiro["pid"], primeiro["tid"], primeiro["tag"]), (1234, 5678, "ActivityManager"))
        self.assertTrue(primeiro["message"].startswith("Start proc 4321"))
        self.assertEqual(entradas[2]["tag"], "libc")
        self.assertEqual(entradas[2]["message"], "Fatal signal 11 (SIGSEGV), code 1, fault addr 0x0")
        self.assertIsNone(android_devlog.parse_threadtime("--------- beginning of main"))
        self.assertIsNone(android_devlog.parse_threadtime(""))

    def test_virada_de_ano(self):
        e = android_devlog.parse_threadtime(LOGCAT[0], datetime(2027, 1, 1, 0, 0, 1))
        self.assertTrue(e["time"].startswith("2026-12-09"))

    def test_go_ios(self):
        msg = json.dumps({"msg": "Dec  9 10:11:12 iPhone SpringBoard(FrontBoard)[58] <Error>: deu ruim"})
        kind, e = ios_devlog.parse_go_ios_line(msg, AGORA)
        self.assertEqual(kind, "entry")
        self.assertEqual((e["process"], e["pid"], e["level"], e["subsystem"], e["message"]),
                         ("SpringBoard", 58, "error", "FrontBoard", "deu ruim"))
        self.assertEqual(e["time"], "2026-12-09 10:11:12.000")
        self.assertIsNone(e["tid"])
        _, cru = ios_devlog.parse_go_ios_line('{"msg": "texto qualquer"}', AGORA)
        self.assertEqual(cru["message"], "texto qualquer")
        self.assertIsNone(ios_devlog.parse_go_ios_line('{"level":"info","msg":"connecting","time":"x"}'))
        self.assertIsNone(ios_devlog.parse_go_ios_line(""))

    def test_registro_do_conversor(self):
        linhas = [
            {"timestamp": "2026-12-09T13:11:12.123456789Z", "pid": 58, "thread_id": 77,
             "process": "/System/Library/CoreServices/SpringBoard.app/SpringBoard", "log_type": "Default",
             "subsystem": "com.apple.sb", "category": "x", "message": "oi", "euid": 501},
            {"time": 1_765_285_872_123_000_000, "pid": 1, "log_type": "Fault", "message": "f"},
            {"timestamp": "2026-12-09T10:00:00Z", "log_type": "Info", "process": "a", "message": "i"},
        ]
        e = ios_devlog.entry_from_record(linhas[0])
        self.assertEqual((e["process"], e["tid"], e["level"], e["subsystem"]), ("SpringBoard", 77, "notice",
                                                                                "com.apple.sb"))
        self.assertRegex(e["time"], r"^2026-12-09 \d\d:11:12\.123$")
        self.assertEqual(ios_devlog.entry_from_record(linhas[1])["level"], "fault")
        self.assertEqual(ios_devlog.entry_from_record(linhas[2])["level"], "info")
        self.assertIsNone(ios_devlog.entry_from_record({"message": "sem hora"}))
        self.assertIsNone(ios_devlog.entry_from_record([1, 2]))
        salvo = _entry(seq=3)
        self.assertEqual(ios_devlog.entry_from_record(salvo)["message"], "Ola mundo")

    def test_falhas_android(self):
        texto = "\n".join([
            "--------- beginning of crash",
            "12-09 10:11:12.404  4321  4321 E AndroidRuntime: FATAL EXCEPTION: main",
            "12-09 10:11:12.404  4321  4321 E AndroidRuntime: Process: com.exemplo.app, PID: 4321",
            "12-09 10:11:12.404  4321  4321 E AndroidRuntime: java.lang.NullPointerException",
            "12-09 10:20:00.000  5555  5555 F DEBUG   : pid: 5555, tid: 5555, name: x  >>> com.outro.app <<<",
        ])
        grupos = android_devlog.group_crash_buffer(texto)
        self.assertEqual([g["process"] for g in grupos], ["com.exemplo.app", "com.outro.app"])
        self.assertEqual(grupos[0]["path"], "logcat-crash:0")
        self.assertIn("NullPointerException", grupos[0]["text"])
        ls = ("total 8\n-rw-rw---- 1 tombstoned system 123456 2026-12-09 10:11 tombstone_00\n"
              "-rw-rw---- 1 tombstoned system 999 2026-12-09 10:11 tombstone_00.pb\n")
        self.assertEqual(android_devlog.parse_tombstones(ls), [{
            "path": "/data/tombstones/tombstone_00", "name": "tombstone_00", "process": "tombstone",
            "size": 123456, "modified": "2026-12-09 10:11:00"}])
        self.assertEqual(android_devlog.bugreport_percent("[ 42%] generating bugreport"), 42)
        self.assertEqual(device_logs.crash_process("MeuApp-2026-12-09-101112.ips"), "MeuApp")
        self.assertEqual(device_logs.crash_process("JetsamEvent.ips"), "JetsamEvent")
        self.assertEqual(android_devlog.parse_ps("PID NAME\n1 init\n4321 com.exemplo.app\n"),
                         {1: "init", 4321: "com.exemplo.app"})


class TestFiltro(unittest.TestCase):
    def test_cada_campo(self):
        e = _entry(level="error", tag=None)
        casos = [
            ({"min_level": "error"}, True), ({"min_level": "fault"}, False),
            ({"process": "springb"}, True), ({"process": "kernel"}, False),
            ({"pid": 10}, True), ({"pid": 11}, False),
            ({"text": "OLA"}, True), ({"text": "tchau"}, False),
            ({"regex": r"^Ola\s"}, True), ({"regex": "^ola"}, False),
            ({"subsystem": "com.apple"}, True), ({"subsystem": "apple"}, False),
            ({"exclude": "mundo"}, False), ({"exclude": "springboard"}, False), ({"exclude": "xyz"}, True),
            ({"text": "", "process": None}, True),
        ]
        for filtro, esperado in casos:
            with self.subTest(filtro=filtro):
                self.assertEqual(LogFilter(filtro).matches(e), esperado)

    def test_subsistema_vale_para_tag_no_android(self):
        e = _entry(subsystem=None, category=None, tag="ActivityManager")
        self.assertTrue(LogFilter({"subsystem": "Activity"}).matches(e))

    def test_invalidos(self):
        for filtro in ({"regex": "(abc"}, {"min_level": "verbose"}, {"pid": "dez"}, {"pid": True},
                       {"text": 5}, {"text": "x" * 600}, "texto"):
            with self.subTest(filtro=filtro), self.assertRaises(InvalidInputError):
                LogFilter(filtro)


class TestAnelELotes(unittest.TestCase):
    def test_anel_conta_o_que_saiu(self):
        svc, _ = _servico(capacity=5)
        svc.ingest(None, [_entry(message=f"m{i}") for i in range(8)])
        st = svc.status()
        self.assertEqual((st["total"], st["dropped"], st["buffer_size"], st["matched"]), (8, 3, 5, 8))
        res = svc.set_filter({"text": "m7"})
        self.assertEqual(res["matched"], 1)
        self.assertEqual([e["message"] for e in res["entries"]], ["m7"])
        self.assertEqual(res["entries"][0]["seq"], 8)
        svc.clear()
        self.assertEqual(svc.status()["total"], 0)

    def test_lotes_de_no_maximo_n_so_com_o_que_passa(self):
        svc, notas = _servico(batch_max=3)
        svc.set_filter({"min_level": "error"})
        svc.ingest(None, [_entry(level="error")] * 7 + [_entry(level="debug")] * 4)
        svc.flush()
        self.assertEqual([len(p["entries"]) for m, p in notas], [3, 3, 1])
        self.assertTrue(all(m == "devlog.entries" for m, _ in notas))
        self.assertEqual(notas[-1][1]["total"], 11)
        self.assertEqual(notas[-1][1]["matched"], 7)
        notas.clear()
        svc.flush()
        self.assertEqual(notas, [])

    def test_filtro_tira_da_fila_o_que_deixou_de_passar(self):
        svc, notas = _servico()
        svc.ingest(None, [_entry(message="a"), _entry(message="b")])
        svc.set_filter({"text": "b"})
        svc.flush()
        self.assertEqual([e["message"] for e in notas[0][1]["entries"]], ["b"])


class TestArquivos(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, True)
        patcher = mock.patch.dict(os.environ, {"MOBAILE_LOG_DIR": str(self.tmp / "logs")})
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_salvar_log_e_jsonl(self):
        svc, _ = _servico()
        svc.platform, svc.device_id = "ios", UDID
        svc.ingest(None, [_entry(message="linha 1\nlinha 2"), _entry(level="error", message="erro")])
        svc.set_filter({"min_level": "error"})
        log = svc.save("log")
        self.assertEqual(log["count"], 1)
        self.assertTrue(Path(log["path"]).name.startswith(f"ios-{UDID}-"))
        self.assertIn(str(Path("aparelho")), log["path"])
        texto = Path(log["path"]).read_text(encoding="utf-8")
        self.assertIn("error   SpringBoard[10:11] (com.apple.springboard:app): erro", texto)
        tudo = svc.save("jsonl", only_filtered=False)
        linhas = Path(tudo["path"]).read_text(encoding="utf-8").splitlines()
        self.assertEqual(len(linhas), 2)
        self.assertEqual(json.loads(linhas[0])["message"], "linha 1\nlinha 2")
        self.assertEqual(tudo["bytes"], Path(tudo["path"]).stat().st_size)
        with self.assertRaises(InvalidInputError):
            svc.save("xml")
        svc.clear()
        with self.assertRaises(InvalidInputError):
            svc.save("log")

    def test_carregar_jsonl_salvo_ou_convertido(self):
        svc, _ = _servico()
        arquivo = self.tmp / "x.jsonl"
        arquivo.write_text("\n".join([
            json.dumps(_entry(seq=1, message="salvo")),
            json.dumps({"timestamp": "2026-12-09T10:00:00.5Z", "pid": 3, "log_type": "Error",
                        "process": "/usr/bin/a", "message": "convertido"}),
            "lixo", "",
        ]), encoding="utf-8")
        res = svc.load(str(arquivo))
        self.assertEqual((res["total"], res["source"]), (2, "archive"))
        self.assertEqual([e["message"] for e in res["entries"]], ["salvo", "convertido"])
        self.assertEqual(svc.set_filter({"min_level": "error"})["matched"], 1)
        with self.assertRaises(InvalidInputError):
            svc.load(str(self.tmp / "nao-existe.jsonl"))

    def test_leitura_de_falha_corta_em_512_kb(self):
        grande = "A" * (600 * 1024)
        svc, _ = _servico()
        svc.run_ios = mock.Mock(return_value={"name": "x.ips", "text": grande, "truncated": False})
        res = svc.crash_read("ios", UDID, "/Retired/x.ips")
        self.assertTrue(res["truncated"])
        self.assertEqual(len(res["text"].encode()), 512 * 1024)
        self.assertEqual(res["format"], "ips")
        texto, cortado = ios_devlog.truncate_bytes("é".encode() * 10, 5)
        self.assertTrue(cortado)
        self.assertEqual(texto, "éé")
        with self.assertRaises(InvalidInputError):
            svc.crash_read("ios", UDID, "/../../etc/passwd")

    def test_falhas_android_lista_le_e_copia(self):
        crash = ("12-09 10:11:12.404  4321  4321 E AndroidRuntime: FATAL EXCEPTION: main\n"
                 "12-09 10:11:12.404  4321  4321 E AndroidRuntime: Process: com.exemplo.app, PID: 4321\n")

        def adb(args, _t):
            if "ls" in args:
                return 1, b"ls: /data/tombstones: Permission denied", b""
            if "crash" in args:
                return 0, crash.encode(), b""
            return 1, b"", b"denied"

        svc, _ = _servico(adb_run=adb)
        lista = svc.crash_list("android", "emulator-5554")["reports"]
        self.assertEqual([r["process"] for r in lista], ["com.exemplo.app"])
        self.assertNotIn("text", lista[0])
        lido = svc.crash_read("android", "emulator-5554", lista[0]["path"])
        self.assertIn("FATAL EXCEPTION", lido["text"])
        self.assertEqual(lido["format"], "text")
        copia = svc.crash_pull("android", "emulator-5554", [lista[0]["path"]])
        self.assertIn(str(Path("logs") / "falhas"), copia["folder"])
        self.assertTrue(Path(copia["files"][0]).read_text(encoding="utf-8").startswith("12-09"))
        with self.assertRaises(InvalidInputError):
            svc.crash_pull("android", "emulator-5554", ["/sdcard/../x"])

    def test_arquivo_de_log_com_conversor_falso(self):
        svc, _ = _servico()

        def filho(args, **kw):
            Path(args[2], "logdata.LiveData.tracev3").write_bytes(b"x" * 10)
            kw["on_line"]({"status": "collecting", "elapsed": 2})
            return {"path": args[2], "bytes": 10}

        svc.run_ios = filho
        conversor = self.tmp / "conversor.py"
        conversor.write_text(textwrap.dedent("""
            import json, sys
            saida = sys.argv[sys.argv.index("--output") + 1]
            with open(saida, "w", encoding="utf-8") as f:
                for i in range(3):
                    f.write(json.dumps({"timestamp": "2026-12-09T10:00:00Z", "pid": i, "log_type": "Info",
                                        "process": "p", "message": f"m{i}"}) + "\\n")
        """), encoding="utf-8")
        svc.find_unifiedlog = lambda: "conversor"
        fases = []
        with mock.patch.object(ios_devlog, "unifiedlog_command",
                               lambda exe, a, o: [sys.executable, str(conversor), "--output", str(o)]):
            res = svc.logarchive_collect("ios", UDID, 5, progress=lambda m, p: fases.append((m, p)))
        self.assertTrue(res["path"].endswith(".logarchive"))
        self.assertEqual((res["converted"], res["count"], res["bytes"]), (True, 3, 10))
        self.assertEqual(fases[-1][1], 100)
        self.assertEqual(svc.load(res["jsonl_path"])["total"], 3)
        svc.find_unifiedlog = lambda: None
        sem = svc.logarchive_collect("ios", UDID, None)
        self.assertEqual((sem["converted"], sem["jsonl_path"], sem["count"]), (False, None, None))
        with self.assertRaises(InvalidInputError):
            svc.logarchive_collect("android", "emulator-5554")
        with self.assertRaises(InvalidInputError):
            svc.logarchive_collect("ios", UDID, 0)

    def test_bugreport_com_progresso(self):
        svc, _ = _servico()

        def falso(cmd, on_line, **_kw):
            Path(cmd[-1]).write_bytes(b"PK")
            on_line("[ 50%] generating bugreport")
            return 0, []

        fases = []
        with mock.patch.object(devlog_proc, "run_lines", falso):
            res = svc.bugreport_collect("android", "emulator-5554", progress=lambda m, p: fases.append(p))
        self.assertEqual(res["bytes"], 2)
        self.assertIn(50, fases)
        with self.assertRaises(InvalidInputError):
            svc.bugreport_collect("ios", UDID)


class TestFilhos(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def _svc(self):
        svc, notas = _servico(batch_interval=0.05)
        svc.ios_env = lambda: None
        svc.start_timeout = 5
        svc.go_ios_timeout = 2
        self.addCleanup(svc.stop)
        return svc, notas

    def test_cai_no_go_ios_quando_o_filho_nao_conecta(self):
        svc, notas = self._svc()
        svc.ios_command = lambda _u: _script(self.tmp, "pmd3.py", """
            import json
            print(json.dumps({"error": "O iPhone nao confia neste computador.", "kind": "NotPairedError"}))
        """)
        svc.go_ios_command = lambda u: _script(self.tmp, "goios.py", """
            import json, sys, time
            print(json.dumps({"msg": "Dec  9 10:11:12 iPhone kernel[0] <Notice>: oi do go-ios"}), flush=True)
            time.sleep(30)
        """)
        res = svc.start("ios", UDID)
        self.assertEqual((res["source"], res["running"]), ("go_ios", True))
        self.assertTrue(_espera(lambda: any(m == "devlog.entries" for m, _ in notas)))
        entrada = next(p for m, p in notas if m == "devlog.entries")["entries"][0]
        self.assertEqual((entrada["process"], entrada["message"]), ("kernel", "oi do go-ios"))
        self.assertEqual(svc.stop(), {"running": False, "total": 1})

    def test_sem_go_ios_o_erro_do_filho_sobe(self):
        svc, _ = self._svc()
        svc.ios_command = lambda _u: _script(self.tmp, "pmd3.py", 'print(\'{"error": "Desbloqueie o iPhone."}\')')
        svc.go_ios_command = lambda _u: None
        with self.assertRaises(DeviceNotReadyError) as ctx:
            svc.start("ios", UDID)
        self.assertIn("Desbloqueie", str(ctx.exception))
        self.assertFalse(svc.is_running())

    def test_simulador_e_recusado(self):
        svc, _ = self._svc()
        with self.assertRaises(InvalidInputError):
            svc.start("ios", "1A2B3C4D-1111-2222-3333-444455556666")

    def test_queda_do_filho_vira_devlog_stopped(self):
        svc, notas = self._svc()
        svc.ios_command = lambda _u: _script(self.tmp, "pmd3.py", """
            import json, time
            print(json.dumps({"status": "ready"}), flush=True)
            print(json.dumps({"time": "2026-12-09 10:00:00.000", "pid": 1, "process": "a", "level": "info",
                              "message": "ultimo"}), flush=True)
            time.sleep(0.5)
            print(json.dumps({"error": "O iPhone escolhido nao esta mais conectado."}), flush=True)
        """)
        self.assertEqual(svc.start("ios", UDID)["source"], "os_trace")
        self.assertTrue(_espera(lambda: any(m == "devlog.stopped" for m, _ in notas)))
        metodos = [m for m, _ in notas]
        self.assertLess(metodos.index("devlog.entries"), metodos.index("devlog.stopped"))
        parada = next(p for m, p in notas if m == "devlog.stopped")
        self.assertIn("nao esta mais conectado", parada["message"])
        self.assertIn("cabo", parada["message"])
        self.assertFalse(svc.is_running())

    def test_logcat_falso_e_idempotente(self):
        svc, notas = self._svc()
        linhas = json.dumps(LOGCAT)
        svc.logcat_command = lambda _s: _script(self.tmp, "logcat.py", f"""
            import json, time
            for linha in json.loads({linhas!r}):
                print(linha, flush=True)
            time.sleep(30)
        """)
        primeiro = svc.start("android", "emulator-5554")
        self.assertEqual(primeiro["source"], "logcat")
        self.assertEqual(svc.start("android", "emulator-5554")["started_at"], primeiro["started_at"])
        self.assertTrue(_espera(lambda: svc.status()["total"] == len(LOGCAT)))
        self.assertTrue(_espera(lambda: sum(len(p["entries"]) for m, p in notas if m == "devlog.entries")
                                == len(LOGCAT)))


class TestRPC(unittest.TestCase):
    def setUp(self):
        from mobaile.rpc.server import EngineServer

        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.out = io.StringIO()
        self.server = EngineServer(out=self.out)
        self.addCleanup(self.server.shutdown)

    def call(self, method, params=None):
        return self.server.handle_message(
            json.dumps({"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}}))

    def notificacoes(self, metodo):
        linhas = [json.loads(linha) for linha in self.out.getvalue().splitlines() if linha.strip()]
        return [n["params"] for n in linhas if n.get("method") == metodo]

    def test_ciclo_completo_com_filho_falso(self):
        self.call("session.select_device", {"platform": "ios", "device_id": UDID})
        svc = self.server.devlog
        svc.ios_env = lambda: None
        svc.ios_command = lambda _u: _script(self.tmp, "pmd3.py", """
            import json, time
            print(json.dumps({"status": "ready"}), flush=True)
            for nivel in ("info", "error"):
                print(json.dumps({"time": "2026-12-09 10:00:00.000", "pid": 7, "process": "MeuApp",
                                  "level": nivel, "message": "msg " + nivel}), flush=True)
            time.sleep(30)
        """)
        res = self.call("devlog.start", {"filter": {"min_level": "error"}})["result"]
        self.assertEqual((res["platform"], res["device_id"], res["source"]), ("ios", UDID, "os_trace"))
        self.assertTrue(_espera(lambda: self.notificacoes("devlog.entries")))
        lote = self.notificacoes("devlog.entries")[0]
        self.assertEqual([e["message"] for e in lote["entries"]], ["msg error"])
        self.assertEqual(set(lote), {"entries", "matched", "total", "dropped"})
        st = self.call("devlog.status")["result"]
        self.assertEqual((st["running"], st["total"], st["matched"], st["filter"]),
                         (True, 2, 1, {"min_level": "error"}))
        filtrado = self.call("devlog.filter", {"filter": {}})["result"]
        self.assertEqual(filtrado["matched"], 2)
        erro = self.call("devlog.filter", {"filter": {"regex": "[x"}})["error"]
        self.assertEqual(erro["data"]["code"], "invalid_input")
        self.assertEqual(self.call("devlog.stop")["result"], {"running": False, "total": 2})
        self.assertTrue(self.call("devlog.clear")["result"]["cleared"])

    def test_sem_aparelho_explica(self):
        erro = self.call("devlog.start")["error"]
        self.assertEqual(erro["data"]["code"], "invalid_input")

    def test_falhas_e_coletas_passam_pela_sessao(self):
        self.call("session.select_device", {"platform": "ios", "device_id": UDID})
        self.server.devlog.run_ios = mock.Mock(return_value={"reports": [
            {"path": "/MeuApp-2026-12-09-101112.ips", "name": "MeuApp-2026-12-09-101112.ips", "size": 9,
             "modified": "2026-12-09 10:11:12"}]})
        lista = self.call("crash.list")["result"]["reports"]
        self.assertEqual(lista[0]["process"], "MeuApp")
        self.assertEqual(self.server.devlog.run_ios.call_args.args[0], ["crash-list", UDID])
        erro = self.call("bugreport.collect")["error"]
        self.assertEqual(erro["data"]["code"], "invalid_input")

    def test_encerramento_para_a_captura(self):
        with mock.patch.object(self.server.devlog, "stop", wraps=self.server.devlog.stop) as parar:
            self.server.shutdown()
        parar.assert_called()


class TestFilhoReal(unittest.TestCase):
    def test_argparse_do_filho(self):
        with self.assertRaises(SystemExit) as ctx, mock.patch("sys.stdout", new=io.StringIO()):
            ios_devlog.main(["--help"])
        self.assertEqual(ctx.exception.code, 0)

    def test_filho_sem_pymobiledevice3_avisa_em_json(self):
        saida = io.StringIO()
        with mock.patch.object(ios_devlog.ios_device_log, "is_available", return_value=False), \
             mock.patch("sys.stdout", new=saida):
            self.assertEqual(ios_devlog.main(["stream", UDID]), 1)
        self.assertIn("pymobiledevice3", json.loads(saida.getvalue())["error"])

    def test_run_child_traduz_erro(self):
        def falso(cmd, on_line, **_kw):
            on_line('{"error": "Desbloqueie o iPhone."}')
            return 1, []

        with mock.patch.object(devlog_proc, "run_lines", falso), self.assertRaises(AdapterError) as ctx:
            ios_devlog.run_child(["crash-list", UDID], timeout=5)
        self.assertIn("Desbloqueie", str(ctx.exception))

    def test_motor_nao_importa_pymobiledevice3(self):
        import subprocess

        codigo = ("import sys; import mobaile.rpc.server, mobaile.services.device_logs; "
                  "print(any(m.startswith('pymobiledevice3') for m in sys.modules))")
        env = dict(os.environ, PYTHONPATH=str(Path(device_logs.__file__).resolve().parents[2]))
        saida = subprocess.run([sys.executable, "-c", codigo], capture_output=True, text=True, env=env,
                               timeout=120, check=True)
        self.assertEqual(saida.stdout.strip(), "False")


if __name__ == "__main__":
    unittest.main()
