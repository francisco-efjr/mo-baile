"""Portabilidade do motor para o Windows (ADR 0009).

Daqui não há Windows: estes testes simulam o que muda nele (sem `O_NOFOLLOW`,
`fchmod`, `getuid`, `killpg`, `SIGKILL`; `IS_WINDOWS` ligado). A prova de
verdade é a suíte inteira no job `windows-latest` do CI.
"""

from __future__ import annotations

import os
import signal
import subprocess
import sys
import tempfile
import textwrap
import time
import unittest
from pathlib import Path
from unittest.mock import MagicMock, patch

from mobaile import compat
from mobaile.security import paths

ENGINE_SRC = Path(__file__).resolve().parents[2] / "src"


class TestMotorSobeSemApiPosix(unittest.TestCase):
    """Cada módulo importa, e o `engine.hello` responde, sem as APIs que o Windows não tem."""

    def test_importa_todos_os_modulos_e_responde_ao_hello(self):
        script = textwrap.dedent(
            """
            import os, signal, json, io, pkgutil, importlib
            for nome in ("O_NOFOLLOW", "O_DIRECTORY", "fchmod", "getuid", "killpg", "getpgid", "setsid"):
                if hasattr(os, nome):
                    delattr(os, nome)
            for nome in ("SIGKILL", "SIGSTOP", "SIGHUP"):
                if hasattr(signal, nome):
                    delattr(signal, nome)
            import mobaile
            falhas = []
            for info in pkgutil.walk_packages(mobaile.__path__, "mobaile."):
                # input_events precisa do Quartz (só macOS) e já cai em import tardio.
                if info.name.endswith(("input_events", "__main__")):
                    continue
                try:
                    importlib.import_module(info.name)
                except Exception as exc:
                    falhas.append(f"{info.name}: {exc!r}")
            assert not falhas, falhas
            from mobaile.rpc.server import EngineServer
            saida = io.StringIO()
            server = EngineServer(out=saida)
            resposta = server.handle_message(json.dumps({"jsonrpc": "2.0", "id": 1, "method": "engine.hello", "params": {"protocol_version": 2, "client": "teste"}}))
            assert resposta["result"]["engine_version"] == mobaile.__version__, resposta
            print("ok")
            """
        )
        env = {**os.environ, "PYTHONPATH": str(ENGINE_SRC), "MOBAILE_LOG_DIR": tempfile.mkdtemp()}
        proc = subprocess.run([sys.executable, "-c", script], capture_output=True, text=True, timeout=120, env=env)
        self.assertEqual(proc.returncode, 0, proc.stderr[-3000:])
        self.assertIn("ok", proc.stdout)


class TestCaminhosNoWindows(unittest.TestCase):
    def setUp(self):
        self.raiz = Path(tempfile.mkdtemp(prefix="mobaile-compat-"))

    def test_logs_em_localappdata(self):
        with patch("sys.platform", "win32"), patch.dict(os.environ, {"LOCALAPPDATA": str(self.raiz)}):
            self.assertEqual(compat.user_logs_dir(), self.raiz / "Mo baile" / "Logs")

    def test_logs_dir_no_windows_recusa_link(self):
        alvo = self.raiz / "alvo"
        alvo.mkdir()
        link = self.raiz / "logs"
        link.symlink_to(alvo, target_is_directory=True)
        with patch.object(compat, "IS_WINDOWS", True), patch.dict(os.environ, {"MOBAILE_LOG_DIR": str(link)}), \
             self.assertRaises(OSError):
            paths.logs_dir()

    def test_logs_dir_no_windows_cria_a_pasta(self):
        destino = self.raiz / "novo" / "logs"
        with patch.object(compat, "IS_WINDOWS", True), patch.dict(os.environ, {"MOBAILE_LOG_DIR": str(destino)}):
            self.assertEqual(paths.logs_dir(), destino)
        self.assertTrue(destino.is_dir())

    def test_gravacao_atomica_pelo_caminho(self):
        alvo = self.raiz / "spec.json"
        alvo.write_bytes(b"velho")
        with patch.object(compat, "IS_WINDOWS", True):
            paths.write_file_atomic(alvo, b"novo\n")
        self.assertEqual(alvo.read_bytes(), b"novo\n")
        self.assertEqual([p.name for p in self.raiz.iterdir()], ["spec.json"], "sobrou temporário")

    def test_gravacao_atomica_pelo_caminho_recusa_link(self):
        real = self.raiz / "real.json"
        real.write_bytes(b"intocado")
        link = self.raiz / "spec.json"
        link.symlink_to(real)
        with patch.object(compat, "IS_WINDOWS", True), self.assertRaises(OSError):
            paths.write_file_atomic(link, b"ataque")
        self.assertEqual(real.read_bytes(), b"intocado")

    def test_gravacao_atomica_pelo_caminho_recusa_somente_leitura(self):
        alvo = self.raiz / "travado.json"
        alvo.write_bytes(b"x")
        alvo.chmod(0o400)
        self.addCleanup(alvo.chmod, 0o600)
        with patch.object(compat, "IS_WINDOWS", True), self.assertRaises(PermissionError):
            paths.write_file_atomic(alvo, b"y")

    def test_ferramentas_procuradas_no_sdk_e_no_winget(self):
        with patch.object(compat, "IS_WINDOWS", True), patch.object(compat, "IS_MACOS", False), \
             patch("shutil.which", return_value=None), \
             patch.dict(os.environ, {"LOCALAPPDATA": str(self.raiz), "ANDROID_HOME": ""}, clear=False):
            candidatos = compat.tool_candidates("adb", sdk_subdir="platform-tools")
        self.assertIn(str(self.raiz / "Android" / "Sdk" / "platform-tools" / "adb.exe"), candidatos)
        self.assertIn(str(self.raiz / "Microsoft" / "WinGet" / "Links" / "adb.exe"), candidatos)
        self.assertFalse(any(c.startswith("/opt/homebrew") for c in candidatos))

    def test_nome_do_executavel(self):
        with patch.object(compat, "IS_WINDOWS", True):
            self.assertEqual(compat.executable_name("scrcpy"), "scrcpy.exe")
            self.assertEqual(compat.executable_name("adb.exe"), "adb.exe")
        with patch.object(compat, "IS_WINDOWS", False):
            self.assertEqual(compat.executable_name("adb"), "adb")


class TestProcessosNoWindows(unittest.TestCase):
    def test_grupo_proprio_por_creationflags(self):
        with patch.object(compat, "IS_WINDOWS", True), \
             patch.object(subprocess, "CREATE_NEW_PROCESS_GROUP", 0x200, create=True):
            self.assertEqual(compat.new_process_group_kwargs(), {"creationflags": 0x200})
            self.assertEqual(compat.interruptible_kwargs(), {"creationflags": 0x200})
        with patch.object(compat, "IS_WINDOWS", False):
            self.assertEqual(compat.new_process_group_kwargs(), {"start_new_session": True})
            self.assertEqual(compat.interruptible_kwargs(), {})

    def test_interromper_manda_ctrl_break(self):
        processo = MagicMock()
        with patch.object(compat, "IS_WINDOWS", True), patch.object(signal, "CTRL_BREAK_EVENT", 1, create=True):
            compat.interrupt_process(processo)
        processo.send_signal.assert_called_once_with(1)

    def test_interromper_sem_grupo_cai_no_terminate(self):
        processo = MagicMock()
        processo.send_signal.side_effect = OSError("sem grupo")
        with patch.object(compat, "IS_WINDOWS", True), patch.object(signal, "CTRL_BREAK_EVENT", 1, create=True):
            compat.interrupt_process(processo)
        processo.terminate.assert_called_once()

    def test_parada_do_grupo_usa_taskkill(self):
        processo = MagicMock(pid=4242, _mobaile_job=None)
        processo.poll.return_value = None
        with patch.object(compat, "IS_WINDOWS", True), patch("subprocess.run") as run:
            compat.signal_process_group(processo, "terminate")
            compat.signal_process_group(processo, "kill")
        chamadas = [c.args[0] for c in run.call_args_list]
        self.assertEqual(chamadas, [["taskkill", "/PID", "4242", "/T"], ["taskkill", "/PID", "4242", "/T", "/F"]])

    def test_grupo_vivo_no_windows_e_o_processo(self):
        processo = MagicMock(returncode=None, _mobaile_job=None)
        with patch.object(compat, "IS_WINDOWS", True):
            self.assertTrue(compat.group_alive(processo))
            processo.returncode = 0
            self.assertFalse(compat.group_alive(processo))

    def test_parada_de_verdade_no_sistema_atual(self):
        """Os três degraus encerram um filho real que ignora o primeiro pedido."""
        filho = subprocess.Popen(
            [sys.executable, "-c", "import signal, time; signal.signal(signal.SIGINT, signal.SIG_IGN); time.sleep(60)"],
            **compat.new_process_group_kwargs(),
        )
        self.addCleanup(filho.kill)
        for degrau, _prazo in compat.STOP_LADDER:
            if not compat.group_alive(filho):
                break
            compat.signal_process_group(filho, degrau)
            try:
                filho.wait(timeout=3)
            except subprocess.TimeoutExpired:
                continue
        self.assertIsNotNone(filho.wait(timeout=5))


class TestGrupoDeProcessosDeVerdade(unittest.TestCase):
    def test_neto_orfao_tambem_e_encerrado(self):
        """O principal sai e deixa um neto: o grupo continua vivo até o degrau final.

        No Windows, é o Job Object que alcança o neto órfão; no POSIX, a sessão própria.
        """
        script = (
            "import subprocess, sys; "
            "subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)']); "
            "print('ok', flush=True)"
        )
        pai = subprocess.Popen([sys.executable, "-c", script], stdout=subprocess.PIPE, text=True,
                               **compat.new_process_group_kwargs())
        compat.track_process_group(pai)
        self.addCleanup(lambda: compat.signal_process_group(pai, "kill") if compat.group_alive(pai) else None)
        self.assertEqual(pai.stdout.readline().strip(), "ok")
        pai.wait(timeout=10)
        pai.stdout.close()
        self.assertTrue(compat.group_alive(pai), "o neto deveria contar como vivo")
        compat.signal_process_group(pai, "kill")
        limite = time.monotonic() + 10
        while compat.group_alive(pai) and time.monotonic() < limite:
            time.sleep(0.05)
        self.assertFalse(compat.group_alive(pai), "o neto órfão sobreviveu à parada do grupo")


class TestStdioDoProtocolo(unittest.TestCase):
    def test_utf8_e_lf(self):
        script = (
            "from mobaile import compat; compat.configure_stdio_for_protocol(); "
            "import sys; sys.stdout.write('ação\\n'); sys.stdout.flush()"
        )
        env = {**os.environ, "PYTHONPATH": str(ENGINE_SRC), "PYTHONIOENCODING": "latin-1"}
        proc = subprocess.run([sys.executable, "-c", script], capture_output=True, timeout=60, env=env)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(proc.stdout, "ação\n".encode())


if __name__ == "__main__":
    unittest.main()
