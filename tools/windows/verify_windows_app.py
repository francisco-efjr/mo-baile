#!/usr/bin/env python3
"""Confere o pacote do Mo baile para Windows, como o `make verify-native` no Mac.

Prova três coisas, e só então imprime OK:

1. a versão do app (MoBaile.exe) é a do VERSION;
2. o motor embutido (`engine/src/mobaile`) é idêntico ao `engine/src/mobaile`
   do repositório, arquivo por arquivo (sem `__pycache__`);
3. o Python embutido sobe esse motor e responde ao `engine.hello` com a
   versão certa, sem enxergar o PYTHONPATH de quem roda.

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

    python = pacote / "engine" / "python" / "python.exe"
    if not python.is_file():
        raise SystemExit(f"FALHA: {python} não existe")
    if os.name == "nt" and pular_handshake:
        print(f"OK parcial {versao}: app e motor idêntico ({len(embutido)} arquivos); "
              "handshake pulado (Python de outra arquitetura)")
    elif os.name == "nt":
        handshake(python, versao)
        print(f"OK Mo baile {versao} para Windows: app, motor idêntico ({len(embutido)} arquivos) e handshake do Python embutido")
    else:
        print(f"OK parcial {versao}: motor idêntico ({len(embutido)} arquivos); app e handshake só no Windows")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
