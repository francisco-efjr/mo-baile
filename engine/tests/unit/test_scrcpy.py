import os
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest.mock import MagicMock, patch

from mobaile import compat
from mobaile.adapters import scrcpy as scrcpy_mod
from mobaile.adapters.scrcpy import ScrcpyManager, exit_message


class TestScrcpyManager(unittest.TestCase):
    def test_build_command_default(self):
        manager = ScrcpyManager(scrcpy_path="/opt/homebrew/bin/scrcpy")
        cmd = manager.build_command("SERIAL0002")
        self.assertEqual(cmd[0], "/opt/homebrew/bin/scrcpy")
        self.assertIn("-s", cmd)
        self.assertIn("SERIAL0002", cmd)
        self.assertIn("--max-fps=60", cmd)
        self.assertIn("--stay-awake", cmd)
        self.assertIn("--no-audio", cmd)

    # `is_available()` confere se o binario existe no disco. Sem o patch, o
    # teste so passava em maquina com scrcpy instalado naquele caminho exato.
    @patch.object(compat, "track_process_group")
    @patch("os.path.isfile", return_value=True)
    @patch("subprocess.Popen")
    def test_start_and_stop_mirror(self, mock_popen, _mock_isfile, _job):
        mock_process = MagicMock()
        mock_process.poll.return_value = None
        mock_process.stdout.readline.return_value = b""
        # O vigia espera o fim do processo; aqui ele so "termina" no fim do teste.
        fim = threading.Event()
        self.addCleanup(fim.set)
        mock_process.wait.side_effect = lambda timeout=None: fim.wait(timeout) and 0
        mock_popen.return_value = mock_process

        manager = ScrcpyManager(scrcpy_path="/opt/homebrew/bin/scrcpy")
        success = manager.start_mirror("SERIAL0002")
        self.assertTrue(success)
        self.assertTrue(manager.is_running())

        # Para a arvore (scrcpy e o adb que ele abriu), nao so o processo.
        with patch.object(compat, "group_alive", side_effect=[True, False]), \
             patch.object(compat, "signal_process_group") as sinal:
            manager.stop_mirror()
        sinal.assert_called_once_with(mock_process, "terminate")
        self.assertFalse(manager.is_running())

    def test_not_available_when_path_none(self):
        manager = ScrcpyManager(scrcpy_path=None)
        manager.scrcpy_path = None
        self.assertFalse(manager.is_available())
        self.assertFalse(manager.start_mirror("SERIAL0002"))


class TestScrcpyEmbutido(unittest.TestCase):
    """3.32.0: janela embutida no app do Windows, controle opcional e aviso de queda."""

    def test_sem_controle_troca_stay_awake_por_no_control(self):
        cmd = ScrcpyManager(scrcpy_path="scrcpy").build_command("SERIAL0002", control=False)
        self.assertIn("--no-control", cmd)
        self.assertNotIn("--stay-awake", cmd)

    @patch.object(compat, "track_process_group")
    @patch("os.path.isfile", return_value=True)
    @patch("subprocess.Popen")
    def test_embed_usa_titulo_unico_fora_da_tela_e_o_adb_do_motor(self, mock_popen, _isfile, _job):
        proc = MagicMock()
        proc.poll.return_value = None
        proc.pid = 4242
        proc.stdout.readline.return_value = b""
        proc.wait.return_value = 0
        mock_popen.return_value = proc
        manager = ScrcpyManager(scrcpy_path="scrcpy")
        self.assertTrue(manager.start_mirror("SERIAL0002", embed=True, control=False, adb_path="C:/sdk/adb.exe"))
        cmd = mock_popen.call_args.args[0]
        kwargs = mock_popen.call_args.kwargs
        titulo = next(a for a in cmd if a.startswith("--window-title="))
        self.assertTrue(titulo.startswith("--window-title=MoBaile-scrcpy-"))
        self.assertIn("--window-x=-32000", cmd)
        self.assertIn("--window-borderless", cmd)
        self.assertNotIn("--always-on-top", cmd)
        self.assertIn("--no-control", cmd)
        self.assertEqual(kwargs["env"]["ADB"], "C:/sdk/adb.exe")
        self.assertEqual(manager.window_title, titulo.split("=", 1)[1])
        with patch.object(compat, "group_alive", return_value=False):
            manager.stop_mirror()

    def test_queda_sozinho_avisa_e_parada_pedida_nao(self):
        avisos = []
        manager = ScrcpyManager(scrcpy_path=sys.executable, on_exit=lambda d, m: avisos.append((d, m)))
        with patch("os.path.isfile", return_value=True), patch.object(manager, "build_command", return_value=[
                sys.executable, "-c", "print('ERROR: device unauthorized'); raise SystemExit(1)"]):
            self.assertTrue(manager.start_mirror("SERIAL0002", embed=True))
        prazo = time.monotonic() + 10
        while not avisos and time.monotonic() < prazo:
            time.sleep(0.05)
        self.assertEqual(avisos[0][0], "SERIAL0002")
        self.assertIn("autorizou", avisos[0][1])
        self.assertFalse(manager.is_running())

        avisos.clear()
        with patch("os.path.isfile", return_value=True), patch.object(manager, "build_command", return_value=[
                sys.executable, "-c", "import time; time.sleep(30)"]):
            manager.start_mirror("SERIAL0002", embed=True)
        manager.stop_mirror()
        time.sleep(0.5)
        self.assertEqual(avisos, [])

    def test_mensagem_de_queda_generica_mostra_o_erro(self):
        self.assertIn("ERROR: boom", exit_message(["INFO: x", "ERROR: boom"], 2))
        self.assertIn("codigo 2", exit_message([], 2))

    def test_scrcpy_do_pacote_vem_antes_do_sistema(self):
        with tempfile.TemporaryDirectory() as tmp:
            pasta = Path(tmp) / "scrcpy"
            pasta.mkdir()
            exe = pasta / compat.executable_name("scrcpy")
            exe.write_bytes(b"")
            with patch.dict(os.environ, {"MOBAILE_ANDROID_TOOLS_DIR": tmp}):
                self.assertEqual(scrcpy_mod.bundled_dir(), pasta)
                self.assertEqual(ScrcpyManager().scrcpy_path, str(exe))


if __name__ == "__main__":
    unittest.main()
