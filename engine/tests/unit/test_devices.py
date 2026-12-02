"""Deteccao automatica de alvos conectados.

O servico existia no projeto e nao era usado por ninguem: nenhuma chamada, zero
cobertura. Como "descoberta automatica de dispositivos" e feature anunciada do
produto, o caminho certo era liga-lo ao contrato, e nao remove-lo.
"""

import threading
import time
import unittest
from unittest.mock import MagicMock, patch

from mobaile.services.devices import DeviceWatcher


class FakeADB:
    def __init__(self, devices=None):
        self.devices = devices or []

    def list_devices(self):
        return list(self.devices)


class FakeIOS:
    def __init__(self, sims=None):
        self.sims = sims or []

    def list_booted_simulators(self):
        return list(self.sims)


def watcher(adb=None, ios=None, platform="android", handler=None):
    return DeviceWatcher(
        adb_bridge=adb or FakeADB(),
        ios_bridge=ios or FakeIOS(),
        on_device_changed=handler or MagicMock(),
        target_platform=platform,
        poll_interval=0.02,
    )


class TestDeteccao(unittest.TestCase):
    def test_avisa_quando_o_aparelho_aparece(self):
        eventos = []
        adb = FakeADB()
        w = watcher(adb=adb, handler=lambda p, d: eventos.append((p, d)))

        self.assertIsNone(w.poll_once())
        adb.devices = [("emulator-5554", "device")]
        self.assertEqual(w.poll_once(), "emulator-5554")
        self.assertEqual(eventos, [("android", "emulator-5554")])

    def test_nao_repete_aviso_para_o_mesmo_aparelho(self):
        eventos = []
        adb = FakeADB([("emulator-5554", "device")])
        w = watcher(adb=adb, handler=lambda p, d: eventos.append((p, d)))
        for _ in range(5):
            w.poll_once()
        self.assertEqual(len(eventos), 1, "so a transicao gera evento")

    def test_avisa_quando_o_aparelho_some(self):
        eventos = []
        adb = FakeADB([("emulator-5554", "device")])
        w = watcher(adb=adb, handler=lambda p, d: eventos.append((p, d)))
        w.poll_once()
        adb.devices = []
        self.assertIsNone(w.poll_once())
        self.assertEqual(eventos[-1], ("none", ""))

    def test_aparelho_nao_autorizado_e_ignorado(self):
        # Selecionar um alvo em `unauthorized` faria toda operacao seguinte
        # falhar sem explicacao util para quem esta usando.
        adb = FakeADB([("R58N12ABCDE", "unauthorized"), ("emulator-5554", "offline")])
        self.assertIsNone(watcher(adb=adb).poll_once())

    def test_troca_de_plataforma_forca_nova_deteccao(self):
        eventos = []
        adb = FakeADB([("emulator-5554", "device")])
        ios = FakeIOS([("UDID-1", "iPhone 15")])
        w = watcher(adb=adb, ios=ios, platform="android", handler=lambda p, d: eventos.append((p, d)))
        w.poll_once()
        w.set_platform("ios")
        w.poll_once()
        self.assertEqual(eventos, [("android", "emulator-5554"), ("ios", "UDID-1")])

    def test_falha_do_adb_nao_derruba_a_varredura(self):
        class ADBQuebrado:
            def list_devices(self):
                raise OSError("adb morreu")

        w = watcher(adb=ADBQuebrado())
        self.assertIsNone(w.poll_once(), "falha vira log, nao excecao")

    def test_plataforma_desconhecida_nao_encontra_nada(self):
        self.assertIsNone(watcher(platform="symbian").poll_once())


class TestFerramentaIndisponivel(unittest.TestCase):
    """adb presente mas inutilizável.

    Encontrado em QA: o binário existia e não tinha bit de execução. O
    PermissionError subia cru até a fronteira RPC, que devolvia erro interno
    com stack trace em vez de dizer o que estava errado.
    """

    def test_adb_sem_permissao_vira_erro_tipado(self):
        from unittest.mock import patch

        from mobaile.adapters.adb import ADBBridge
        from mobaile.domain.errors import ToolNotFoundError

        bridge = ADBBridge(adb_path="/caminho/adb")
        with patch("subprocess.run", side_effect=PermissionError(13, "Permission denied")), \
             self.assertRaises(ToolNotFoundError) as ctx:
            bridge._run_cmd(["devices"])
        self.assertIn("permissão de execução", str(ctx.exception))

    def test_listagem_degrada_sem_derrubar(self):
        from unittest.mock import patch

        from mobaile.adapters.adb import ADBBridge

        bridge = ADBBridge(adb_path="/caminho/adb")
        with patch("subprocess.run", side_effect=PermissionError(13, "Permission denied")):
            self.assertEqual(bridge.list_devices(), [])
            self.assertEqual(bridge.list_devices_typed(), [])


class TestPartidaAFrioDoServidor(unittest.TestCase):
    """Duas chamadas ao adb com o daemon parado disputam a porta 5037.

    Encontrado na conferência do app do Windows (3.29.4): a tela Início e a
    lista de aparelhos chamavam `adb devices` juntas, a perdedora saía com 1 e
    "cannot connect to daemon", e a lista de aparelhos voltava vazia.
    """

    def _fake_run(self, respostas):
        chamadas = []

        def run(cmd, **_kwargs):
            chamadas.append(cmd[1:])
            ret, out, err = respostas.pop(0)
            return MagicMock(returncode=ret, stdout=out, stderr=err)

        return run, chamadas

    def test_daemon_fora_do_ar_sobe_o_servidor_e_repete(self):
        from mobaile.adapters.adb import ADBBridge

        run, chamadas = self._fake_run([
            (1, b"", b"adb.exe: failed to check server version: cannot connect to daemon"),
            (0, b"", b"* daemon started successfully"),
            (0, b"List of devices attached\nemulator-5554\tdevice\n", b""),
        ])
        bridge = ADBBridge(adb_path="/caminho/adb")
        with patch("subprocess.run", side_effect=run):
            self.assertEqual(bridge.list_devices(), [("emulator-5554", "device")])
        self.assertEqual(chamadas, [["devices"], ["start-server"], ["devices"]])

    def test_outra_falha_nao_repete(self):
        from mobaile.adapters.adb import ADBBridge

        run, chamadas = self._fake_run([(1, b"", b"error: device 'X' not found")])
        bridge = ADBBridge(adb_path="/caminho/adb")
        with patch("subprocess.run", side_effect=run):
            ret, _, _ = bridge._run_cmd(["-s", "X", "shell", "true"])
        self.assertEqual(ret, 1)
        self.assertEqual(len(chamadas), 1)

    def test_aviso_de_partida_com_sucesso_nao_repete(self):
        # Com o daemon parado, o adb escreve "daemon not running; starting now"
        # no stderr e sai com 0: isso é sucesso.
        from mobaile.adapters.adb import ADBBridge

        run, chamadas = self._fake_run([
            (0, b"List of devices attached\n", b"* daemon not running; starting now at tcp:5037"),
        ])
        bridge = ADBBridge(adb_path="/caminho/adb")
        with patch("subprocess.run", side_effect=run):
            self.assertEqual(bridge.list_devices(), [])
        self.assertEqual(len(chamadas), 1)

    def test_comando_do_proprio_servidor_nao_repete(self):
        from mobaile.adapters.adb import ADBBridge

        run, chamadas = self._fake_run([(1, b"", b"cannot connect to daemon")])
        bridge = ADBBridge(adb_path="/caminho/adb")
        with patch("subprocess.run", side_effect=run):
            bridge._run_cmd(["kill-server"])
        self.assertEqual(len(chamadas), 1)


class TestCicloDeVida(unittest.TestCase):
    def test_stop_descarta_listagem_que_termina_depois_da_parada(self):
        started, release = threading.Event(), threading.Event()
        notifications = []
        adb = FakeADB()

        def list_devices():
            started.set()
            release.wait(3)
            return [("emulator-5554", "device")]

        adb.list_devices = list_devices
        w = watcher(adb=adb, handler=lambda *args: notifications.append(args))
        w.start()
        worker = w._thread
        try:
            self.assertTrue(started.wait(1))
            with patch.object(worker, "join"):
                w.stop()
            release.set()
            worker.join(1)
            self.assertFalse(worker.is_alive())
            self.assertEqual(notifications, [], "vigia parado nao pode selecionar alvo tardiamente")
        finally:
            w._stop_event.set()
            release.set()
            worker.join(1)

    def test_start_nao_ressuscita_vigia_que_ainda_esta_parando(self):
        started, release = threading.Event(), threading.Event()
        adb = FakeADB()

        def list_devices():
            started.set()
            release.wait(3)
            return []

        adb.list_devices = list_devices
        w = watcher(adb=adb)
        w.start()
        worker = w._thread
        try:
            self.assertTrue(started.wait(1))
            with patch.object(worker, "join"):
                w.stop()
            w.start()
            self.assertIs(w._thread, worker, "listagem anterior ainda viva: nao pode criar outra")
            self.assertTrue(w._stop_event.is_set())
        finally:
            w._stop_event.set()
            release.set()
            worker.join(1)
            if w._thread is not None and w._thread is not worker:
                w._thread.join(1)

    def test_start_e_stop(self):
        w = watcher()
        self.assertFalse(w.is_running())
        w.start()
        self.assertTrue(w.is_running())
        w.stop()
        self.assertFalse(w.is_running())

    def test_start_repetido_nao_cria_segunda_thread(self):
        antes = threading.active_count()
        w = watcher()
        w.start()
        w.start()
        self.assertEqual(threading.active_count(), antes + 1)
        w.stop()

    def test_stop_e_notado_imediatamente(self):
        # Com `time.sleep(poll_interval)` o encerramento esperava o ciclo
        # inteiro; com intervalo grande, a aplicacao parecia travar ao fechar.
        w = DeviceWatcher(
            adb_bridge=FakeADB(), ios_bridge=FakeIOS(),
            on_device_changed=MagicMock(), target_platform="android",
            poll_interval=30.0,
        )
        w.start()
        time.sleep(0.05)
        inicio = time.time()
        w.stop()
        self.assertLess(time.time() - inicio, 1.0, "stop nao pode esperar o intervalo de varredura")

    def test_laco_detecta_de_verdade_em_execucao(self):
        eventos = []
        adb = FakeADB()
        w = watcher(adb=adb, handler=lambda p, d: eventos.append((p, d)))
        w.start()
        try:
            time.sleep(0.05)
            adb.devices = [("emulator-5554", "device")]
            deadline = time.time() + 2.0
            while not eventos and time.time() < deadline:
                time.sleep(0.02)
        finally:
            w.stop()
        self.assertEqual(eventos, [("android", "emulator-5554")])


if __name__ == "__main__":
    unittest.main()


class TestProntidaoDeBoot(unittest.TestCase):
    """O `adb` diz `device` antes de a interface do Android subir.

    Regressao: com um emulador recem-iniciado, `devices.list` devolvia
    `ready: true` assim que o `adbd` respondia. A interface entao selecionava o
    alvo, lia `screen.size` e capturava a tela nesse intervalo. O resultado
    observado foi tamanho errado (1080x1088 num aparelho de 1080x2400) e quadro
    rasgado no espelho, sem nada reler depois.
    """

    def bridge(self, estado_adb, boot_completed):
        from mobaile.adapters.adb import ADBBridge

        ponte = ADBBridge(adb_path="adb")
        ponte.list_devices = lambda: [("emulator-5554", estado_adb)]
        ponte.get_device_model = lambda _serial: "Pixel_9"
        ponte.is_boot_completed = lambda _serial: boot_completed
        return ponte

    def test_emulador_ainda_subindo_nao_conta_como_pronto(self):
        alvo = self.bridge("device", boot_completed=False).list_devices_typed()[0]
        self.assertEqual(alvo.state, "booting")
        self.assertFalse(alvo.is_ready)

    def test_com_boot_concluido_o_alvo_fica_pronto(self):
        alvo = self.bridge("device", boot_completed=True).list_devices_typed()[0]
        self.assertEqual(alvo.state, "device")
        self.assertTrue(alvo.is_ready)

    def test_estado_que_ja_nao_era_device_passa_intacto(self):
        """`unauthorized` e `offline` tem diagnostico proprio na interface e nao
        podem ser reescritos como `booting`."""
        alvo = self.bridge("unauthorized", boot_completed=False).list_devices_typed()[0]
        self.assertEqual(alvo.state, "unauthorized")


class TestLeituraDeBootCompleted(unittest.TestCase):
    def ponte_com_saida(self, retorno):
        from mobaile.adapters.adb import ADBBridge

        ponte = ADBBridge(adb_path="adb")
        ponte._run_cmd = lambda *a, **k: retorno
        return ponte

    def test_um_significa_concluido(self):
        self.assertTrue(self.ponte_com_saida((0, b"1\n", b"")).is_boot_completed("emulator-5554"))

    def test_zero_significa_ainda_subindo(self):
        self.assertFalse(self.ponte_com_saida((0, b"0\n", b"")).is_boot_completed("emulator-5554"))

    def test_saida_vazia_significa_ainda_subindo(self):
        self.assertFalse(self.ponte_com_saida((0, b"", b"")).is_boot_completed("emulator-5554"))

    def test_falha_de_leitura_conta_como_concluido(self):
        """Aparelho fisico que nao responde ao getprop no tempo esperado nao
        pode sumir da lista por causa disso: dos dois modos de errar, este e o
        menos danoso."""
        import subprocess

        from mobaile.adapters.adb import ADBBridge

        ponte = ADBBridge(adb_path="adb")

        def estoura(*_a, **_k):
            raise subprocess.TimeoutExpired(cmd="adb", timeout=5)

        ponte._run_cmd = estoura
        self.assertTrue(ponte.is_boot_completed("emulator-5554"))


class TestTrocaDePlataformaDuranteAListagem(unittest.TestCase):
    """Regressao: `adb devices` em voo quando a sessao passa para iOS.

    A plataforma era lida depois da listagem, entao o resultado Android saia
    rotulado como iOS e punha um serial Android numa sessao de simulador.
    """

    def test_listagem_da_plataforma_anterior_e_descartada(self):
        listando, soltar = threading.Event(), threading.Event()

        class ADBLento(FakeADB):
            def list_devices(self):
                listando.set()
                soltar.wait(5)
                return [("R58M123ABC", "device")]

        handler = MagicMock()
        w = watcher(adb=ADBLento(), ios=FakeIOS([("SIM-1", "iPhone")]), handler=handler)
        rodada = threading.Thread(target=w.poll_once)
        rodada.start()
        self.assertTrue(listando.wait(2))
        w.set_platform("ios")
        soltar.set()
        rodada.join(2)

        handler.assert_not_called()
        self.assertIsNone(w.current_device_id)
        self.assertEqual(w.poll_once(), "SIM-1")
        handler.assert_called_once_with("ios", "SIM-1")


class TestAlvoDaSessao(unittest.TestCase):
    """A escolha manual do aparelho nao pode ser desfeita pelo vigia (M1).

    O vigia elegia sempre `targets[0]`. Com emulador e aparelho fisico
    conectados, escolher o segundo era revertido no poll seguinte e ainda
    gerava um `device.changed` que religava o espelho.
    """

    def _dois_alvos(self):
        eventos = []
        adb = FakeADB([("emulator-5554", "device"), ("R58N12ABCDE", "device")])
        w = watcher(adb=adb, handler=lambda p, d: eventos.append((p, d)))
        w.poll_once()
        eventos.clear()
        return w, adb, eventos

    def test_escolha_manual_do_segundo_alvo_nao_volta_para_o_primeiro(self):
        w, _adb, eventos = self._dois_alvos()
        w.set_target("android", "R58N12ABCDE")
        for _ in range(3):
            self.assertEqual(w.poll_once(), "R58N12ABCDE")
        self.assertEqual(eventos, [], "o servidor ja sabe do alvo; avisar religaria o espelho")

    def test_selecionar_o_unico_alvo_nao_gera_aviso_redundante(self):
        eventos = []
        adb = FakeADB([("emulator-5554", "device")])
        w = watcher(adb=adb, handler=lambda p, d: eventos.append((p, d)))
        w.poll_once()
        eventos.clear()
        w.set_target("android", "emulator-5554")
        w.poll_once()
        self.assertEqual(eventos, [])

    def test_alvo_escolhido_some_com_outro_presente_volta_para_o_outro(self):
        w, adb, eventos = self._dois_alvos()
        w.set_target("android", "R58N12ABCDE")
        adb.devices = [("emulator-5554", "device")]
        self.assertEqual(w.poll_once(), "emulator-5554")
        self.assertEqual(eventos, [("android", "emulator-5554")])

    def test_outro_alvo_some_com_o_escolhido_presente_nao_avisa(self):
        w, adb, eventos = self._dois_alvos()
        w.set_target("android", "R58N12ABCDE")
        adb.devices = [("R58N12ABCDE", "device")]
        self.assertEqual(w.poll_once(), "R58N12ABCDE")
        self.assertEqual(eventos, [])

    def test_sem_alvo_escolhido_elege_o_primeiro_como_antes(self):
        eventos = []
        adb = FakeADB([("emulator-5554", "device"), ("R58N12ABCDE", "device")])
        w = watcher(adb=adb, handler=lambda p, d: eventos.append((p, d)))
        w.set_target("android", None)
        w.poll_once()
        self.assertEqual(eventos, [("android", "emulator-5554")])

    def test_troca_de_plataforma_pelo_set_target_descarta_listagem_em_voo(self):
        started, release = threading.Event(), threading.Event()
        eventos = []
        adb = FakeADB()

        def list_devices():
            started.set()
            release.wait(3)
            return [("emulator-5554", "device")]

        adb.list_devices = list_devices
        ios = FakeIOS([("UDID-1", "iPhone 15")])
        w = watcher(adb=adb, ios=ios, platform="android", handler=lambda p, d: eventos.append((p, d)))
        t = threading.Thread(target=w.poll_once)
        t.start()
        self.assertTrue(started.wait(2))
        w.set_target("ios", "UDID-1")
        release.set()
        t.join(3)
        self.assertEqual(eventos, [], "a listagem era da plataforma anterior")


class TestAvisoDeListagem(unittest.TestCase):
    """`on_targets_listed` avisa em toda listagem valida, e so nelas (A-4)."""

    def test_avisa_com_os_ids_mesmo_sem_transicao(self):
        avisos = []
        adb = FakeADB([("emulator-5554", "device"), ("R58N12ABCDE", "offline")])
        w = DeviceWatcher(adb_bridge=adb, ios_bridge=FakeIOS(), on_device_changed=MagicMock(),
                          target_platform="android", poll_interval=0.02,
                          on_targets_listed=lambda p, ids: avisos.append((p, ids)))
        w.poll_once()
        w.poll_once()
        self.assertEqual(avisos, [("android", ["emulator-5554"])] * 2)

    def test_nao_avisa_depois_de_parado_nem_com_listagem_de_outra_plataforma(self):
        avisos = []
        adb = FakeADB([("emulator-5554", "device")])
        w = DeviceWatcher(adb_bridge=adb, ios_bridge=FakeIOS(), on_device_changed=MagicMock(),
                          target_platform="android", poll_interval=0.02,
                          on_targets_listed=lambda p, ids: avisos.append((p, ids)))
        w._stop_event.set()
        self.assertIsNone(w.poll_once())
        self.assertEqual(avisos, [])

        w._stop_event.clear()
        original = adb.list_devices

        def troca_no_meio():
            w.set_target("ios", None)
            return original()

        adb.list_devices = troca_no_meio
        self.assertIsNone(w.poll_once())
        self.assertEqual(avisos, [])

    def test_falha_na_listagem_nao_avisa(self):
        avisos = []

        class ADBQuebrado:
            def list_devices(self):
                raise OSError("adb morreu")

        w = DeviceWatcher(adb_bridge=ADBQuebrado(), ios_bridge=FakeIOS(), on_device_changed=MagicMock(),
                          target_platform="android", poll_interval=0.02,
                          on_targets_listed=lambda p, ids: avisos.append((p, ids)))
        w.poll_once()
        self.assertEqual(avisos, [])

