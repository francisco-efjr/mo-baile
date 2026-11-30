"""Configuração comum das suítes do motor.

Os recentes da tela Início são gravados em disco a cada Page Object salvo,
auditoria ou flow exportado. Nos testes, isso vai para uma pasta temporária,
e nunca para `~/Library/Application Support/Mo baile` de quem roda a suíte.
Os logs do motor (`logs_dir()`) seguem a mesma regra: nada em
`~/Library/Logs/Mo baile`. As pastas de execução da aba Execução
(`MOBAILE_RUNS_DIR`) também: nada em `~/Documents/Mo baile/Execuções`.
"""

from __future__ import annotations

import os
import tempfile

import pytest


@pytest.fixture(autouse=True, scope="session")
def _pasta_de_dados_temporaria():
    anterior = os.environ.get("MOBAILE_DATA_DIR")
    with tempfile.TemporaryDirectory(prefix="mobaile-dados-") as pasta:
        os.environ["MOBAILE_DATA_DIR"] = pasta
        yield pasta
    if anterior is None:
        os.environ.pop("MOBAILE_DATA_DIR", None)
    else:
        os.environ["MOBAILE_DATA_DIR"] = anterior


@pytest.fixture(autouse=True, scope="session")
def _pasta_de_logs_temporaria():
    anterior = os.environ.get("MOBAILE_LOG_DIR")
    with tempfile.TemporaryDirectory(prefix="mobaile-logs-") as pasta:
        os.environ["MOBAILE_LOG_DIR"] = pasta
        yield pasta
    if anterior is None:
        os.environ.pop("MOBAILE_LOG_DIR", None)
    else:
        os.environ["MOBAILE_LOG_DIR"] = anterior


@pytest.fixture(autouse=True, scope="session")
def _pasta_de_execucoes_temporaria():
    anterior = os.environ.get("MOBAILE_RUNS_DIR")
    with tempfile.TemporaryDirectory(prefix="mobaile-execucoes-") as pasta:
        os.environ["MOBAILE_RUNS_DIR"] = pasta
        yield pasta
    if anterior is None:
        os.environ.pop("MOBAILE_RUNS_DIR", None)
    else:
        os.environ["MOBAILE_RUNS_DIR"] = anterior


# --------------------------------------------------------------- Windows
#
# A suíte roda também no job `windows-latest` do CI (ADR 0009). Duas coisas
# moram aqui, e em nenhum outro lugar:
#
# 1. Os testes isolam a casa do usuário pelo `HOME`, como no POSIX. No Windows
#    o Python lê `USERPROFILE`; aqui o `HOME`, quando definido, manda. Só nos
#    testes: o motor de verdade segue o sistema.
# 2. O que não se aplica ao Windows é pulado com o motivo à vista, na lista
#    abaixo, e não espalhado pelos arquivos. Cada linha diz por quê. Nada aqui
#    esconde defeito do motor: defeito se corrige em `mobaile.compat`.

import sys  # noqa: E402

if sys.platform == "win32":
    import ntpath

    _expanduser_original = ntpath.expanduser

    def _expanduser_pelo_home(path):
        texto = os.fspath(path)
        home = os.environ.get("HOME")
        if home and isinstance(texto, str) and (texto == "~" or texto[:2] in ("~/", "~\\")):
            return home + texto[1:]
        return _expanduser_original(path)

    ntpath.expanduser = _expanduser_pelo_home
    os.path.expanduser = _expanduser_pelo_home

_PERMISSAO_POSIX = "confere bits de permissão POSIX (0600/0700); no Windows vale a ACL do perfil (mobaile.compat)"
_FAKE_EM_SHELL = "o aparelho/ferramenta falsa é um script #!/bin/sh, que o Windows não executa"
_SO_MACOS = "ferramenta ou caminho só do macOS"

SO_FORA_DO_WINDOWS: dict[str, str] = {
    "tests/unit/test_engine_log.py::TestLogEmArquivo::test_arquivo_0600_pasta_0700_e_token_redigido": _PERMISSAO_POSIX,
    "tests/unit/test_engine_log.py::TestLogEmArquivo::test_faulthandler_escreve_num_arquivo_privado_que_fica_aberto": _PERMISSAO_POSIX,
    "tests/unit/test_engine_log.py::TestLogEmArquivo::test_rotacao_de_1_mb_com_3_copias_e_copia_nova_0600": _PERMISSAO_POSIX,
    "tests/unit/test_appium.py::TestEnderecoDoServidor::test_log_de_outro_dono_segue_sem_log": _PERMISSAO_POSIX,
    "tests/unit/test_appium.py::TestEnderecoDoServidor::test_log_vai_para_a_pasta_de_logs_so_para_o_dono": _PERMISSAO_POSIX,
    "tests/unit/test_ios_cfnetwork.py::test_log_bruto_e_criado_so_para_o_dono": _PERMISSAO_POSIX,
    "tests/unit/test_ios_cfnetwork.py::test_log_bruto_antigo_aberto_para_todos_fica_so_do_dono": _PERMISSAO_POSIX,
    "tests/unit/test_security.py::TestArtefatoExecutavel::test_diretorio_e_arquivo_com_permissao_restrita": _PERMISSAO_POSIX,
    "tests/unit/test_security.py::TestPastaDeLogs::test_pasta_que_ja_existia_frouxa_e_fechada": _PERMISSAO_POSIX,
    "tests/unit/test_security.py::TestPastaDeLogs::test_recusa_symlink": _PERMISSAO_POSIX + " (a recusa do link no Windows está em test_compat)",
    "tests/unit/test_security.py::TestPastaDeLogs::test_respeita_a_variavel_e_cria_com_0700": _PERMISSAO_POSIX,
    "tests/unit/test_appium.py::TestSubidaDoServidor::test_node_ao_lado_do_appium_entra_no_path": _SO_MACOS + " (PATH do Homebrew e do nvm)",
    "tests/unit/test_verify_native_python.py": _SO_MACOS + " (tools/verify_native_app.sh)",
    "tests/unit/test_setup.py::TestSetupService::test_appium_sem_node_no_path_avisa_que_nao_sobe": _SO_MACOS + " (probe falso com caminhos POSIX)",
    "tests/unit/test_setup.py::TestSetupService::test_ios_em_uso_sem_driver_xcuitest_vira_proximo_passo": _SO_MACOS + " (probe falso com caminhos POSIX)",
    "tests/unit/test_setup.py::TestSetupService::test_plataforma_em_uso_vem_primeiro_no_proximo_passo": _SO_MACOS + " (probe falso com caminhos POSIX)",
    "tests/unit/test_setup.py::TestSetupService::test_relatorio_de_terminal": _SO_MACOS + " (probe falso com caminhos POSIX)",
    "tests/unit/test_setup.py::TestSetupService::test_tudo_instalado_nao_deixa_pendencia": _SO_MACOS + " (probe falso com caminhos POSIX)",
    "tests/unit/test_flow_execucao.py": _FAKE_EM_SHELL + "; Flows ainda não estão no app do Windows (ADR 0009)",
    "tests/unit/test_maestro_flow_rpc.py": _FAKE_EM_SHELL + "; Flows ainda não estão no app do Windows (ADR 0009)",
    "tests/unit/test_revisao_b1.py::TestInicioDoVideo": _FAKE_EM_SHELL + " (scrcpy falso)",
    "tests/contract/test_despacho_concorrente.py::TestProcessoDeVerdade::test_sigterm_logo_apos_o_shutdown_nao_interrompe_o_desmonte":
        "no Windows o send_signal(SIGTERM) é TerminateProcess (morte imediata); o front do Windows encerra pelo engine.shutdown e pelo fim do stdin",
    "tests/unit/test_revisao_b1.py::TestDoctorSemConfianca::test_sdk_home_do_projeto_nao_roda_antes_da_confianca": _FAKE_EM_SHELL + " (Python falso do projeto)",
    "tests/contract/test_workspace_rpc.py::TestRevisao::test_r10_pasta_sem_leitura_nao_derruba_a_arvore": _PERMISSAO_POSIX + " (chmod 000 não fecha pasta no Windows)",
    "tests/unit/test_maestro_flow.py::SincroniaTest::test_rastro_gravado_so_local_com_mascara_e_limite": _PERMISSAO_POSIX,
    "tests/unit/test_project_run.py::TestExecucao::test_console_ao_vivo_pasta_e_resumo": _PERMISSAO_POSIX,
    "tests/unit/test_projects.py::TestInterpretadorDoPyCharm::test_nome_do_sdk_no_misc_xml_resolvido_pelo_jdk_table_mais_recente": _SO_MACOS + " (opções do PyCharm em ~/Library)",
    "tests/unit/test_revisao_b1.py::TestAnaliseRobusta::test_expressao_enorme_nao_derruba_a_analise": "a pilha de C do Windows (1 MB) é menor: a análise não cai, mas não lê a config de um arquivo com expressão de 5.000 termos",
    "tests/unit/test_revisao_b1.py::TestAnaliseRobusta::test_pasta_trocada_por_link_entre_conferir_e_abrir_nao_e_atravessada": "sem dir_fd no Windows fica a janela entre conferir e abrir (ADR 0009); criar link lá pede administrador ou Modo de Desenvolvedor",
}


def pytest_collection_modifyitems(config, items):
    if sys.platform != "win32":
        return
    for item in items:
        for prefixo, motivo in SO_FORA_DO_WINDOWS.items():
            if item.nodeid == prefixo or item.nodeid.startswith(prefixo + "::"):
                item.add_marker(pytest.mark.skip(reason=f"Windows: {motivo}"))
                break
