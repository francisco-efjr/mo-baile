#!/usr/bin/env python3
"""Confere o pacote do Mo baile para Windows, como o `make verify-native` no Mac.

Prova cinco coisas, e só então imprime OK:

1. a versão do app (MoBaile.exe) é a do VERSION;
2. o motor embutido (`engine/src/mobaile`) é idêntico ao `engine/src/mobaile`
   do repositório, arquivo por arquivo (sem `__pycache__`);
3. as ferramentas do iPhone de `tools/windows/ios-tools.json` (go-ios e o
   WebDriverAgent) estão em `tools/ios` com o SHA-256 fixado;
4. o Python embutido sobe esse motor e responde ao `engine.hello` com a
   versão certa, sem enxergar o PYTHONPATH de quem roda;
5. o mesmo Python roda `-m pymobiledevice3 version` na versão fixada em
   `requirements-embed.txt` (prova o pywin32 no ._pth e as DLLs dele).

    python tools/windows/verify_windows_app.py dist/MoBaile-3.29.0-windows-x64

`--skip-handshake` só para o pacote arm64 conferido num Windows x64, onde o
Python arm64 não roda. O resultado diz isso: não é um OK completo.

Só a biblioteca padrão: roda no CI e no Windows do dono.
"""

from __future__ import annotations

import hashlib
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def tree_digest(base: Path) -> dict[str, str]:
    saida = {}
    for caminho in sorted(base.rglob("*")):
        if caminho.is_file() and "__pycache__" not in caminho.parts and caminho.suffix != ".pyc":
            saida[caminho.relative_to(base).as_posix()] = hashlib.sha256(caminho.read_bytes()).hexdigest()
    return saida


def exe_version(exe: Path) -> str | None:
    """Versão do arquivo pelo PowerShell (o recurso de versão do .exe)."""
    if os.name != "nt":
        return None
    proc = subprocess.run(
        ["powershell", "-NoProfile", "-Command", f"(Get-Item -LiteralPath '{exe}').VersionInfo.ProductVersion"],
        capture_output=True, text=True, timeout=60, check=False,
    )
    return proc.stdout.strip().split("+")[0] or None


def ios_tools(pacote: Path) -> int:
    """Confere cada arquivo do manifesto pelo SHA-256. Devolve quantos."""
    manifesto = json.loads((ROOT / "tools" / "windows" / "ios-tools.json").read_text(encoding="utf-8"))
    destino = pacote / Path(manifesto["destino"].replace("\\", "/"))
    total = 0
    for ferramenta in manifesto["ferramentas"]:
        for relativo, esperado in ferramenta["conferir"].items():
            arquivo = destino / relativo
            if not arquivo.is_file():
                raise SystemExit(f"FALHA: {ferramenta['nome']}: {arquivo} não existe")
            recebido = hashlib.sha256(arquivo.read_bytes()).hexdigest()
            if recebido != esperado:
                raise SystemExit(f"FALHA: {ferramenta['nome']}: SHA-256 de {relativo} é {recebido}, esperado {esperado}")
            total += 1
    return total


def android_tools(pacote: Path) -> str:
    """scrcpy no pacote, vindo de um zip do manifesto (origem.json). Devolve o resumo."""
    manifesto = json.loads((ROOT / "tools" / "windows" / "android-tools.json").read_text(encoding="utf-8"))
    destino = pacote / Path(manifesto["destino"].replace("\\", "/"))
    resumos = []
    for nome in sorted({f["nome"] for f in manifesto["ferramentas"]}):
        entradas = [f for f in manifesto["ferramentas"] if f["nome"] == nome]
        pasta = destino / entradas[0]["extrair"]
        origem_arq = pasta / "origem.json"
        if not origem_arq.is_file():
            raise SystemExit(f"FALHA: {nome}: {origem_arq} não existe")
        origem = json.loads(origem_arq.read_text(encoding="utf-8-sig"))
        if not any(origem.get("sha256") == f["sha256"] and origem.get("arch") == f["arch"] for f in entradas):
            raise SystemExit(f"FALHA: {nome}: origem {origem} não está no android-tools.json")
        for essencial in ("scrcpy.exe", "scrcpy-server", "adb.exe"):
            if not (pasta / essencial).is_file():
                raise SystemExit(f"FALHA: {nome}: {essencial} faltando em {pasta}")
        resumos.append(f"{nome} {origem['versao']} ({origem['arch']})")
    return ", ".join(resumos)


def airplay_tools(pacote: Path) -> str:
    """UxPlay (3.33.0) do commit fixado em airplay-tools.json. Ausente: só no arm64."""
    manifesto = json.loads((ROOT / "tools" / "windows" / "airplay-tools.json").read_text(encoding="utf-8"))
    pasta = pacote / Path(manifesto["destino"].replace("\\", "/")) / "uxplay"
    if not pasta.is_dir():
        return "AirPlay fora do pacote"
    origem_arq = pasta / "origem.json"
    if not origem_arq.is_file():
        raise SystemExit(f"FALHA: uxplay: {origem_arq} não existe")
    origem = json.loads(origem_arq.read_text(encoding="utf-8-sig"))
    if origem.get("commit") != manifesto["commit"]:
        raise SystemExit(f"FALHA: uxplay: commit {origem.get('commit')} difere do airplay-tools.json")
    for essencial in manifesto["essenciais"]:
        if not (pasta / Path(essencial.replace("\\", "/"))).is_file():
            raise SystemExit(f"FALHA: uxplay: {essencial} faltando em {pasta}")
    if manifesto["commit"] not in (pasta / "SOURCE.txt").read_text(encoding="utf-8", errors="replace"):
        raise SystemExit("FALHA: uxplay: SOURCE.txt não cita o commit fixado")
    return f"UxPlay {origem['versao']} ({origem['arch']})"


def pymobiledevice3_pin() -> str:
    for linha in (ROOT / "tools" / "windows" / "requirements-embed.txt").read_text(encoding="utf-8").splitlines():
        if linha.startswith("pymobiledevice3=="):
            return linha.split("==", 1)[1].split(";")[0].strip()
    raise SystemExit("FALHA: pymobiledevice3 não está fixado em tools/windows/requirements-embed.txt")


def pymobiledevice3(python: Path) -> str:
    """O pymobiledevice3 importa e responde pelo Python embutido, isolado."""
    esperado = pymobiledevice3_pin()
    env = {k: v for k, v in os.environ.items() if not k.startswith("PYTHON")}
    env["PYTHONPATH"] = str(ROOT / "nao-pode-ser-usado")
    proc = subprocess.run(
        [str(python), "-X", "utf8", "-s", "-m", "pymobiledevice3", "version"],
        capture_output=True, text=True, encoding="utf-8", timeout=180, env=env, check=False,
        cwd=python.parent,
    )
    recebida = proc.stdout.strip().splitlines()[-1].strip() if proc.stdout.strip() else ""
    if proc.returncode != 0 or recebida != esperado:
        raise SystemExit(f"FALHA: pymobiledevice3 no Python embutido: saída {recebida!r}, esperado {esperado}."
                         f"\nstderr:\n{proc.stderr[-2000:]}")
    return recebida


def handshake(python: Path, versao: str) -> str:
    env = {k: v for k, v in os.environ.items() if not k.startswith("PYTHON")}
    env["PYTHONPATH"] = str(ROOT / "nao-pode-ser-usado")
    env["MOBAILE_LOG_DIR"] = tempfile.mkdtemp(prefix="mobaile-verify-")
    pedido = {"jsonrpc": "2.0", "id": 1, "method": "engine.hello",
              "params": {"protocol_version": 2, "client": "verify-windows"}}
    fim = {"jsonrpc": "2.0", "id": 2, "method": "engine.shutdown", "params": {}}
    proc = subprocess.run(
        [str(python), "-X", "utf8", "-s", "-m", "mobaile.rpc"],
        input=json.dumps(pedido) + "\n" + json.dumps(fim) + "\n",
        capture_output=True, text=True, encoding="utf-8", timeout=120, env=env, check=False,
        cwd=python.parent,
    )
    for linha in proc.stdout.splitlines():
        msg = json.loads(linha)
        if msg.get("id") == 1:
            if "error" in msg:
                raise SystemExit(f"FALHA: engine.hello respondeu erro: {msg['error']}")
            recebida = msg["result"]["engine_version"]
            if recebida != versao:
                raise SystemExit(f"FALHA: motor embutido na {recebida}, VERSION é {versao}")
            if "\r" in proc.stdout:
                raise SystemExit("FALHA: o stdout do motor tem CR; o protocolo é uma mensagem por linha com LF")
            return recebida
    raise SystemExit(f"FALHA: sem resposta ao engine.hello.\nstderr:\n{proc.stderr[-2000:]}")


def main(argv: list[str]) -> int:
    pular_handshake = "--skip-handshake" in argv
    argv = [a for a in argv if a != "--skip-handshake"]
    if len(argv) != 1:
        print(__doc__)
        return 2
    pacote = Path(argv[0]).resolve()
    versao = (ROOT / "VERSION").read_text(encoding="utf-8").strip()

    exe = pacote / "MoBaile.exe"
    if not exe.is_file():
        raise SystemExit(f"FALHA: {exe} não existe")
    versao_exe = exe_version(exe)
    if versao_exe is not None and versao_exe != versao:
        raise SystemExit(f"FALHA: MoBaile.exe na {versao_exe}, VERSION é {versao}")

    embutido = tree_digest(pacote / "engine" / "src" / "mobaile")
    repositorio = tree_digest(ROOT / "engine" / "src" / "mobaile")
    if embutido != repositorio:
        diferentes = sorted(set(embutido.items()) ^ set(repositorio.items()))[:10]
        raise SystemExit(f"FALHA: motor embutido difere do engine/src: {diferentes}")

    ferramentas = ios_tools(pacote)
    android = android_tools(pacote) + ", " + airplay_tools(pacote)

    python = pacote / "engine" / "python" / "python.exe"
    if not python.is_file():
        raise SystemExit(f"FALHA: {python} não existe")
    if os.name == "nt" and pular_handshake:
        print(f"OK parcial {versao}: app, motor idêntico ({len(embutido)} arquivos) e {ferramentas} ferramentas "
              f"do iPhone conferidas, {android}; handshake e pymobiledevice3 pulados (Python de outra arquitetura)")
    elif os.name == "nt":
        handshake(python, versao)
        pmd3 = pymobiledevice3(python)
        print(f"OK Mo baile {versao} para Windows: app, motor idêntico ({len(embutido)} arquivos), "
              f"{ferramentas} ferramentas do iPhone conferidas, {android}, handshake e pymobiledevice3 {pmd3} no Python embutido")
    else:
        print(f"OK parcial {versao}: motor idêntico ({len(embutido)} arquivos) e {ferramentas} ferramentas do iPhone; "
              "app, handshake e pymobiledevice3 só no Windows")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
