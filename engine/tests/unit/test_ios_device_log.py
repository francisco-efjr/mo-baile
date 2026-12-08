"""Filho `ios_device_log` no Windows: ambiente UTF-8, mensagens e dica de instalação."""

from __future__ import annotations

import unittest
from unittest.mock import MagicMock, patch

from mobaile import compat
from mobaile.adapters import ios_device_log


class ConnectionFailedToUsbmuxdError(Exception):
    """Mesmo nome da exceção do pymobiledevice3: o motor só compara o nome."""


class NotPairedError(Exception):
    pass


class TestNoWindows(unittest.TestCase):
    def setUp(self):
        patch.object(compat, "IS_WINDOWS", True).start()
        self.addCleanup(patch.stopall)

    def test_filho_fala_utf8(self):
        env = ios_device_log._child_env()
        self.assertEqual(env["PYTHONIOENCODING"], "utf-8")
        self.assertEqual(env["PYTHONUTF8"], "1")
        self.assertIn("PYTHONPATH", env)

    def test_popen_le_utf8_em_grupo_proprio(self):
        kwargs = ios_device_log.popen_kwargs()
        self.assertEqual(kwargs["encoding"], "utf-8")
        self.assertEqual(kwargs.get("creationflags"), compat.interruptible_kwargs().get("creationflags"))
        self.assertIn("creationflags", kwargs)

    def test_mensagens_nao_mandam_a_um_mac(self):
        for texto in ios_device_log.friendly_errors().values():
            self.assertNotIn("Mac", texto)
            self.assertNotIn("macOS", texto)
        self.assertEqual(
            ios_device_log._friendly(ConnectionFailedToUsbmuxdError()),
            "Nao foi possivel falar com o servico da Apple (Apple Mobile Device Service). "
            "Instale o suporte a iPhone.",
        )
        self.assertIn("neste computador", ios_device_log._friendly(NotPairedError()))

    def test_dica_inclui_o_servico_da_apple(self):
        dica = ios_device_log.install_hint()
        self.assertIn("pip install pymobiledevice3", dica)
        self.assertIn("winget install --id Apple.AppleMobileDeviceSupport -e", dica)

    def test_listagem_usa_o_mesmo_ambiente_do_filho(self):
        proc = MagicMock(stdout='{"devices": [{"udid": "00008020-000000000000001A", "name": "iPhone de João"}]}\n',
                         stderr="")
        with patch.object(ios_device_log, "is_available", return_value=True), \
             patch("subprocess.run", return_value=proc) as run:
            devices = ios_device_log.list_devices()
        self.assertEqual(devices[0]["name"], "iPhone de João")
        kwargs = run.call_args.kwargs
        self.assertEqual(kwargs["encoding"], "utf-8")
        self.assertEqual(kwargs["env"]["PYTHONUTF8"], "1")
        self.assertIs(kwargs["stdin"], ios_device_log.subprocess.DEVNULL)


class TestNoMac(unittest.TestCase):
    def setUp(self):
        patch.object(compat, "IS_WINDOWS", False).start()
        self.addCleanup(patch.stopall)

    def test_mensagens_do_mac_continuam(self):
        self.assertIn("neste Mac", ios_device_log._friendly(NotPairedError()))
        self.assertIn("usbmuxd do macOS", ios_device_log._friendly(ConnectionFailedToUsbmuxdError()))
        self.assertNotIn("winget", ios_device_log.install_hint())

    def test_ambiente_do_mac_nao_muda(self):
        self.assertNotIn("creationflags", ios_device_log.popen_kwargs())


if __name__ == "__main__":
    unittest.main()
