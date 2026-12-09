"""Caso de uso da aba Relatório: auditar o tagueamento contra a spec do Figma.

Junta as peças portadas do `tag_audit` (projeto bold-kepler) num serviço só,
que o servidor RPC chama:

- `spec`: lê e valida a spec-modelo e devolve o resumo;
- `audit`: cruza a spec com o log (um arquivo, ou os eventos que a escuta de
  Analytics já capturou nesta sessão) e guarda o relatório;
- `export`: grava o board Excalidraw, o HTML, o Markdown e o TSV do último
  relatório;
- `import_prints`: lê os prints dos cards com OCR e grava o rascunho da spec,
  com a lista do que revisar e o checklist de conferência (`.checklist.md`);
- `export_checklist`: grava o checklist em HTML, no padrão do design system;
- `card` e `update_card`: leem e gravam um card da spec, para corrigir o que o
  OCR leu sem abrir o JSON.

O nome dos arquivos, a pasta padrão e o texto de cada variação são regra do
produto e moram aqui: a interface só mostra e escolhe caminhos.
"""

from __future__ import annotations

import datetime
import json
import logging
import os
import threading
from collections.abc import Callable
from pathlib import Path
from typing import Any

from mobaile.domain.errors import InvalidInputError
from mobaile.domain.report import (
    PLATFORMS,
    AuditReport,
    OcrLine,
    ParamCheck,
    SpecTemplate,
    TagEvent,
    VariantResult,
)
from mobaile.ports import TextRecognizer
from mobaile.security import (
    IMAGE_SUFFIXES,
    MAX_LOG_BYTES,
    MAX_SPEC_BYTES,
    prepare_output_dir,
    safe_file_stem,
    unique_path,
    validate_input_dir,
    validate_input_file,
)
from mobaile.services.report.audit import run_audit
from mobaile.services.report.board import build_board, flow_short_label, observation_lines, variant_block_text
from mobaile.services.report.card_reader import build_spec, read_card, review_markdown
from mobaile.services.report.checklist import checklist_html, checklist_markdown, parse_checklist
from mobaile.services.report.documents import (
    divergences_text,
    generate_html,
    generate_markdown,
    generate_tsv,
    variation_text,
)
from mobaile.services.report.firebase_log import events_from_items, items_from_text
from mobaile.services.report.rules import expand_spec

logger = logging.getLogger(__name__)

Progress = Callable[[str, float | None], None]
CheckCancelled = Callable[[], None]

BOARD_FILE = "board_auditoria.excalidraw"
MARKDOWN_FILE = "relatorio_auditoria.md"
TSV_FILE = "relatorio_auditoria.tsv"


def html_file_name(projeto: str, platform: str, when: datetime.datetime) -> str:
    """Nome do HTML: relatorio_<projeto da spec>_<ios|android>_<dd-mm-aaaa>.html."""
    return f"relatorio_{safe_file_stem(projeto, 'spec')}_{platform}_{when.strftime('%d-%m-%Y')}.html"


def checklist_file_name(stem: str, when: datetime.datetime) -> str:
    """Nome do HTML do checklist: checklist_<nome do .checklist.md>_<dd-mm-aaaa>.html."""
    return f"checklist_{safe_file_stem(stem, 'spec')}_{when.strftime('%d-%m-%Y')}.html"


# O checklist é texto que a pessoa edita; mais que isso não saiu do importar.
MAX_CHECKLIST_BYTES = 2 * 1024 * 1024
CHECKLIST_SUFFIX = ".checklist.md"
# Mais que isso não é um card por print: é a pasta errada.
MAX_PRINTS = 300
LOG_SUFFIXES = (".json", ".txt", ".log", ".tsv")


def _no_progress(_message: str, _percent: float | None = None) -> None:
    return None


def _no_check() -> None:
    return None


def _display(value: Any) -> str | None:
    """Valor do log como texto de relatório; `None` quando o parâmetro não veio."""
    if value is None:
        return None
    if isinstance(value, str):
        return value
    return json.dumps(value, ensure_ascii=False)


def _check_payload(check: ParamCheck) -> dict[str, Any]:
    """Um parâmetro conferido. `exported` só aparece quando é falso (export do GA4 sem o parâmetro)."""
    out: dict[str, Any] = {
        "field": check.field, "expected": check.expected, "obtained": _display(check.obtained), "ok": check.ok,
    }
    if not check.exported:
        out["exported"] = False
    return out


class ReportService:
    def __init__(
        self,
        ocr: TextRecognizer | None = None,
        documents_dir: Path | None = None,
        now: Callable[[], datetime.datetime] = datetime.datetime.now,
    ) -> None:
        self._ocr = ocr
        self._documents = documents_dir or (Path.home() / "Documents" / "Mo baile")
        self._now = now
        self._lock = threading.Lock()
        self._last: tuple[AuditReport, Path] | None = None

    # ------------------------------------------------------------------- spec

    @staticmethod
    def _read_spec_json(raw_path: object) -> tuple[Any, Path]:
        path = validate_input_file(raw_path, label="spec", max_bytes=MAX_SPEC_BYTES, suffixes=(".json",))
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
        except UnicodeDecodeError as exc:
            raise InvalidInputError(f"A spec {path.name} não está em UTF-8.") from exc
        except json.JSONDecodeError as exc:
            raise InvalidInputError(
                f"A spec {path.name} não é um JSON válido (linha {exc.lineno}, coluna {exc.colno})."
            ) from exc
        return data, path

    def load_spec(self, raw_path: object) -> tuple[SpecTemplate, Path]:
        data, path = self._read_spec_json(raw_path)
        spec = SpecTemplate.from_dict(data)
        if spec.prints_dir and not Path(spec.prints_dir).expanduser().is_absolute():
            # Relativo à spec, como no tag_audit: a pasta da demanda anda junto.
            spec.prints_dir = str((path.parent / spec.prints_dir).resolve())
        elif spec.prints_dir:
            spec.prints_dir = str(Path(spec.prints_dir).expanduser())
        return spec, path

    def spec(self, raw_path: object) -> dict[str, Any]:
        spec, path = self.load_spec(raw_path)
        return self.spec_summary(spec, path)

    @staticmethod
    def spec_summary(spec: SpecTemplate, path: Path) -> dict[str, Any]:
        sections: list[str] = []
        for card in spec.cards:
            if card.secao not in sections:
                sections.append(card.secao)
        prints_dir = Path(spec.prints_dir) if spec.prints_dir else None
        return {
            "path": str(path),
            "projeto": spec.projeto,
            "versao_especificacao": spec.versao_especificacao,
            "plataforma": spec.plataforma,
            "prints_dir": str(prints_dir) if prints_dir else None,
            "prints_dir_exists": bool(prints_dir and prints_dir.is_dir()),
            # Lista, e não objeto: a ordem dos fluxos é a ordem das colunas.
            "fluxos": [{"key": key, "label": label} for key, label in spec.fluxos.items()],
            "cards": len(spec.cards),
            "variants": len(expand_spec(spec)),
            "sections": sections,
        }

    # --------------------------------------------------------------- auditoria

    def read_log(self, raw_path: object) -> tuple[list[dict[str, Any]], Path]:
        path = validate_input_file(raw_path, label="log", max_bytes=MAX_LOG_BYTES, suffixes=LOG_SUFFIXES)
        content = path.read_text(encoding="utf-8", errors="replace")
        return items_from_text(content), path

    def audit(
        self,
        spec_path: object,
        items: list[dict[str, Any]],
        *,
        source: str,
        log_path: Path | None = None,
        platform: str | None = None,
        progress: Progress = _no_progress,
    ) -> dict[str, Any]:
        """Cruza a spec com os eventos e guarda o relatório para `export`."""
        progress("Lendo a spec", None)
        spec, path = self.load_spec(spec_path)
        chosen = (platform or spec.plataforma).lower()
        if chosen not in PLATFORMS:
            raise InvalidInputError(f"Plataforma inválida: {chosen!r}. Use android ou ios.")
        progress("Normalizando os eventos", 30)
        events, stats = events_from_items(items, chosen)
        progress("Validando as variações", 60)
        report = run_audit(spec, events, chosen, stats)
        with self._lock:
            self._last = (report, path)
        progress("Auditoria concluída", 100)
        logger.info(
            "Auditoria de %s (%s): %d validações, %d OK", spec.projeto, chosen, report.total, report.total_ok,
        )
        return self.report_payload(report, path, source=source, log_path=log_path)

    def report_payload(
        self, report: AuditReport, spec_path: Path, *, source: str, log_path: Path | None = None,
    ) -> dict[str, Any]:
        stats = report.log_stats
        prints = _print_paths(report.spec)
        return {
            "spec": self.spec_summary(report.spec, spec_path),
            "platform": report.platform,
            "source": source,
            "log_path": str(log_path) if log_path else None,
            "log_stats": {key: int(stats.get(key, 0)) for key in ("total_lidos", "da_plataforma", "duplicados", "uteis")},
            "summary": {
                "total": report.total,
                "ok": report.total_ok,
                "divergent": report.total_divergent,
                "missing": report.total_missing,
                "compliance_rate": report.compliance_rate,
                "extras": len(report.extras),
                "alerts": len(report.alerts),
            },
            "results": [self._result_payload(report, i, r, prints) for i, r in enumerate(report.results)],
            "extras": [e.to_dict() for e in report.extras],
            "alerts": [a.to_dict() for a in report.alerts],
            "observations": "\n".join(observation_lines(report)),
            "markdown": generate_markdown(report),
            "tsv": generate_tsv(report),
            # Só num export do GA4: os parâmetros que o arquivo traz.
            **({"exported_fields": list(report.log_stats["exportados"])} if "exportados" in report.log_stats else {}),
        }

    @staticmethod
    def _result_payload(
        report: AuditReport, index: int, result: VariantResult, prints: list[str | None],
    ) -> dict[str, Any]:
        spec = report.spec
        card = spec.cards[result.variant.card_index]
        flow = result.variant.flow
        return {
            "id": index,
            "card_index": result.variant.card_index,
            "section": card.secao,
            "card_title": card.titulo or card.evento,
            "print_path": prints[result.variant.card_index],
            "flow": flow,
            "flow_label": spec.fluxos.get(flow, flow) if flow else None,
            "event": result.variant.event,
            "variation": variation_text(result),
            "status": result.status.value,
            "checks": [_check_payload(c) for c in result.checks],
            # O que a variação espera, já com o fluxo aplicado e na ordem do
            # card. Na não disparada é a única fonte dos valores (não há checks).
            "expected": [
                {"key": key, "value": _display(value)} for key, value in result.variant.expected.items()
            ],
            "matched": _matched_payload(result.matched),
            "occurrences": result.occurrences,
            "older_divergent": result.older_divergent,
            "older_divergences": list(result.older_divergences),
            "ga_screen": result.ga_screen,
            "note": result.variant.note,
            "divergences": divergences_text(result),
            "block": variant_block_text(result, flow_short_label(report, flow)),
        }

    # --------------------------------------------------------- edição do card

    def card(self, raw_path: object, raw_index: object) -> dict[str, Any]:
        """O card como está no JSON, para o formulário de edição."""
        data, _path, index = self._card_source(raw_path, raw_index)
        return card_payload(data, index)

    def update_card(self, raw_path: object, raw_index: object, raw_card: object) -> dict[str, Any]:
        """Grava os textos editados de um card e devolve a spec relida.

        Só os campos do formulário mudam (seção, título, evento, parâmetros,
        variações e a observação em texto); o print, `por_fluxo`,
        `params_por_fluxo`, uma `obs` por fluxo e chaves desconhecidas ficam
        como estavam. A spec inteira é validada antes de gravar, e a gravação
        troca o arquivo de uma vez: um erro nunca deixa o JSON pela metade.
        """
        data, path, index = self._card_source(raw_path, raw_index)
        data["cards"][index] = edited_card(raw_card, data["cards"][index], index + 1)
        self._write_spec(data, path)
        logger.info("Card %d da spec %s editado", index + 1, path.name)
        spec, path = self.load_spec(str(path))
        return {"spec": self.spec_summary(spec, path), "card": card_payload(data, index)}

    def cards(self, raw_path: object) -> dict[str, Any]:
        """Todos os cards como estão no JSON, para o editor de spec do app.

        Abre também o rascunho que ainda não valida (o caso da importação com
        dúvida do OCR): `spec_error` diz o card e o campo a corrigir.
        """
        data, path = self._read_spec_json(raw_path)
        self._card_list(data, path)
        return self._cards_payload(data, path)

    def update_cards(self, raw_path: object, raw_cards: object) -> dict[str, Any]:
        """Grava vários cards de uma vez e devolve a spec relida.

        Cada item é `{card_index, card}`, com o `card` de `update_card`. As
        edições são aplicadas juntas e a spec é validada uma vez só: é o que
        permite consertar um rascunho com mais de um card inválido.
        """
        data, path = self._read_spec_json(raw_path)
        cards = self._card_list(data, path)
        if not isinstance(raw_cards, list) or not raw_cards:
            raise InvalidInputError("'cards' precisa ser uma lista com ao menos um card editado.")
        seen: set[int] = set()
        for item in raw_cards:
            if not isinstance(item, dict):
                raise InvalidInputError("'cards': cada item precisa ter card_index e card.")
            index = item.get("card_index")
            if isinstance(index, bool) or not isinstance(index, int):
                raise InvalidInputError("card_index precisa ser um número inteiro.")
            if not 0 <= index < len(cards):
                raise InvalidInputError(f"O card {index + 1} não existe: a spec tem {len(cards)}.")
            if index in seen:
                raise InvalidInputError(f"O card {index + 1} aparece duas vezes em 'cards'.")
            seen.add(index)
            cards[index] = edited_card(item.get("card"), cards[index], index + 1)
        self._write_spec(data, path)
        logger.info("%d card(s) da spec %s editados", len(seen), path.name)
        spec, path = self.load_spec(str(path))
        return {"spec": self.spec_summary(spec, path), **self._cards_payload(data, path)}

    @staticmethod
    def _write_spec(data: dict[str, Any], path: Path) -> None:
        """Valida a spec inteira e troca o arquivo de uma vez."""
        SpecTemplate.from_dict(data)
        temporary = path.with_name(f".{path.name}.mobaile-tmp")
        temporary.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        os.replace(temporary, path)

    @staticmethod
    def _card_list(data: Any, path: Path) -> list[Any]:
        cards = data.get("cards") if isinstance(data, dict) else None
        if not isinstance(cards, list) or not cards:
            raise InvalidInputError(f"A spec {path.name} não tem cards.")
        for number, card in enumerate(cards, 1):
            if not isinstance(card, dict):
                raise InvalidInputError(f"card {number}: cada card precisa ser um objeto JSON.")
        return cards

    @staticmethod
    def _cards_payload(data: dict[str, Any], path: Path) -> dict[str, Any]:
        try:
            SpecTemplate.from_dict(data)
            error = None
        except InvalidInputError as exc:
            error = str(exc)
        raw_dir = data.get("prints_dir")
        prints_dir = None
        if isinstance(raw_dir, str) and raw_dir:
            folder = Path(raw_dir).expanduser()
            prints_dir = str(folder if folder.is_absolute() else (path.parent / folder).resolve())
        fluxos = data.get("fluxos")
        return {
            "path": str(path),
            "projeto": data.get("projeto") if isinstance(data.get("projeto"), str) else None,
            "spec_error": error,
            "prints_dir": prints_dir,
            "fluxos": [
                {"key": key, "label": label} for key, label in fluxos.items()
                if isinstance(key, str) and isinstance(label, str)
            ] if isinstance(fluxos, dict) else [],
            "cards": [card_payload(data, index) for index in range(len(data["cards"]))],
        }

    def _card_source(self, raw_path: object, raw_index: object) -> tuple[dict[str, Any], Path, int]:
        data, path = self._read_spec_json(raw_path)
        cards = data.get("cards") if isinstance(data, dict) else None
        if not isinstance(cards, list) or not cards:
            raise InvalidInputError(f"A spec {path.name} não tem cards.")
        if isinstance(raw_index, bool) or not isinstance(raw_index, int):
            raise InvalidInputError("card_index precisa ser um número inteiro.")
        if not 0 <= raw_index < len(cards):
            raise InvalidInputError(f"O card {raw_index + 1} não existe: a spec tem {len(cards)}.")
        if not isinstance(cards[raw_index], dict):
            raise InvalidInputError(f"card {raw_index + 1}: cada card precisa ser um objeto JSON.")
        return data, path, raw_index

    # -------------------------------------------------------------- exportação

    def default_export_dir(self, report: AuditReport) -> Path:
        stamp = self._now().strftime("%Y%m%d-%H%M%S")
        name = f"{safe_file_stem(report.spec.projeto)}-{report.platform}-{stamp}"
        return self._documents / "Relatórios" / name

    def export(
        self,
        directory: object = None,
        *,
        info: object = None,
        progress: Progress = _no_progress,
        check_cancelled: CheckCancelled = _no_check,
    ) -> dict[str, Any]:
        """Grava os quatro artefatos do último relatório.

        `info` são os dados opcionais da folha de exportação (versão, conta,
        cooperativa, código do usuário), mostrados no topo do HTML.
        """
        extra = export_info(info)
        with self._lock:
            last = self._last
        if last is None:
            raise InvalidInputError("Nenhuma auditoria para exportar. Rode a auditoria primeiro.")
        report, _ = last
        target = prepare_output_dir(directory if directory else self.default_export_dir(report))
        artefatos: list[tuple[str, str, Callable[[], str]]] = [
            ("board", BOARD_FILE, lambda: json.dumps(build_board(report), ensure_ascii=False)),
            ("html", html_file_name(report.spec.projeto, report.platform, self._now()), lambda: generate_html(report, info=extra)),
            ("markdown", MARKDOWN_FILE, lambda: generate_markdown(report)),
            ("tsv", TSV_FILE, lambda: generate_tsv(report)),
        ]
        files = []
        for step, (kind, name, render) in enumerate(artefatos):
            check_cancelled()
            progress(f"Gerando {name}", round(step / len(artefatos) * 100))
            path = target / name
            path.write_text(render(), encoding="utf-8")
            files.append({"kind": kind, "name": name, "path": str(path), "bytes": path.stat().st_size})
        progress("Relatório exportado", 100)
        logger.info("Relatório exportado em %s", target)
        return {"directory": str(target), "files": files}

    # -------------------------------------------------------------- importação

    def import_prints(
        self,
        prints_dir: object,
        *,
        projeto: str | None = None,
        platform: str = "android",
        spec_path: object = None,
        progress: Progress = _no_progress,
        check_cancelled: CheckCancelled = _no_check,
        ocr_lines: object = None,
    ) -> dict[str, Any]:
        """OCR dos prints, rascunho da spec e lista do que conferir.

        `ocr_lines` (3.34.0): o texto já lido pelo app, `{print: [{t,x,y,w,h,c}]}`
        com a caixa de 0 a 1 e `y` do topo. É como o Windows importa: o OCR do
        próprio sistema (Windows.Media.Ocr) no app, sem o Vision do macOS.
        """
        if ocr_lines is None and self._ocr is None:
            raise InvalidInputError("O OCR de prints não está disponível neste motor.")
        folder = validate_input_dir(prints_dir, label="prints")
        chosen = (platform or "android").lower()
        if chosen not in PLATFORMS:
            raise InvalidInputError(f"Plataforma inválida: {chosen!r}. Use android ou ios.")
        images = sorted(
            p for p in folder.iterdir()
            if p.is_file() and p.suffix.lower() in IMAGE_SUFFIXES and not p.name.startswith(".")
        )
        if not images:
            raise InvalidInputError(f"Nenhuma imagem em {folder}. Use os prints dos cards em PNG ou JPG.")
        if len(images) > MAX_PRINTS:
            raise InvalidInputError(f"{len(images)} imagens em {folder}; o limite é {MAX_PRINTS} prints por spec.")

        if ocr_lines is not None:
            progress(f"Usando o texto lido pelo app em {len(images)} print(s)", None)
            lines = _given_ocr_lines(ocr_lines, images)
        else:
            progress(f"Lendo {len(images)} print(s) com o OCR do macOS", None)
            assert self._ocr is not None
            lines = self._ocr.read(images)
        check_cancelled()
        progress("Interpretando os cards", 80)
        cards = [read_card(lines.get(str(p), []), str(p)) for p in images]
        nome = (projeto or "").strip() or folder.name
        spec, review = build_spec(cards, nome, chosen, str(folder))

        if spec_path:
            destination = validate_spec_destination(spec_path)
        else:
            destination = unique_path(self._documents / "Specs" / f"{safe_file_stem(nome, 'spec')}.json")
        prepare_output_dir(destination.parent, label="specs")
        destination.write_text(json.dumps(spec, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        review_path = destination.with_suffix(".revisao.md")
        review_path.write_text(review_markdown(spec, review), encoding="utf-8")
        checklist_path = destination.with_suffix(CHECKLIST_SUFFIX)
        checklist_path.write_text(
            checklist_markdown(spec, review, spec_name=destination.name, generated_at=self._now()), encoding="utf-8",
        )

        summary: dict[str, Any] | None
        try:
            summary = self.spec_summary(self.load_spec(str(destination))[0], destination)
            spec_error = None
        except InvalidInputError as exc:
            # Rascunho com card sem evento lido, por exemplo: vai assim mesmo para
            # revisão, e a interface diz o que falta antes de auditar.
            summary, spec_error = None, exc.message
        progress("Rascunho da spec gravado", 100)
        return {
            "spec_path": str(destination),
            "review_path": str(review_path),
            "checklist_path": str(checklist_path),
            "spec": summary,
            "spec_error": spec_error,
            "review": [{"print": r["print"], "event": r["evento"], "doubts": list(r["duvidas"])} for r in review],
            "doubts_total": sum(len(r["duvidas"]) for r in review),
        }


    def export_checklist(
        self, raw_path: object = None, directory: object = None, *, spec_path: object = None,
    ) -> dict[str, Any]:
        """Grava o checklist em HTML no padrão do design system, ao lado do .md (ou na pasta pedida).

        O Markdown é a fonte: o que foi marcado ou editado nele vai para o HTML.
        Com `spec_path` (a spec aberta), usa o `.checklist.md` ao lado dela; se
        ele não existe (spec que não veio da importação), gera da spec. Não
        depende de log nem de auditoria: o checklist é só das telas importadas.
        """
        if spec_path is not None and raw_path is None:
            raw_path = str(self._checklist_for_spec(spec_path))
        source = validate_input_file(raw_path, label="checklist", max_bytes=MAX_CHECKLIST_BYTES, suffixes=(".md",))
        try:
            text = source.read_text(encoding="utf-8")
        except UnicodeDecodeError as exc:
            raise InvalidInputError(f"O checklist {source.name} não é texto UTF-8.") from exc
        name = source.name
        stem = name[: -len(CHECKLIST_SUFFIX)] if name.lower().endswith(CHECKLIST_SUFFIX) else source.stem
        target = prepare_output_dir(directory if directory else source.parent)
        now = self._now()
        path = target / checklist_file_name(stem, now)
        path.write_text(checklist_html(text, source_name=name, generated_at=now), encoding="utf-8")
        checks = parse_checklist(text).checks
        done = sum(item.done for item in checks)
        logger.info("Checklist exportado em %s", path)
        return {"path": str(path), "name": path.name, "bytes": path.stat().st_size,
                "total": len(checks), "done": done}

    def _checklist_for_spec(self, spec_path: object) -> Path:
        data, path = self._read_spec_json(spec_path)
        if not isinstance(data, dict):
            raise InvalidInputError(f"A spec {path.name} precisa ser um objeto JSON.")
        checklist = path.with_suffix(CHECKLIST_SUFFIX)
        if not checklist.exists():
            checklist.write_text(
                checklist_markdown(data, [], spec_name=path.name, generated_at=self._now()), encoding="utf-8",
            )
        return checklist


def _pairs(values: Any) -> list[dict[str, Any]]:
    """Objeto do JSON como lista de pares: a ordem dos parâmetros é a do card."""
    if not isinstance(values, dict):
        return []
    return [{"key": key, "value": value} for key, value in values.items()]


def card_payload(data: dict[str, Any], index: int) -> dict[str, Any]:
    card = data["cards"][index]
    obs = card.get("obs")
    variacoes = card.get("variacoes")
    return {
        "card_index": index,
        "cards": len(data["cards"]),
        "secao": card.get("secao") if isinstance(card.get("secao"), str) else None,
        "titulo": card.get("titulo") if isinstance(card.get("titulo"), str) else None,
        "evento": card.get("evento") if isinstance(card.get("evento"), str) else None,
        "print": card.get("print") if isinstance(card.get("print"), str) else None,
        "params": _pairs(card.get("params")),
        "variacoes": [_pairs(v) for v in variacoes] if isinstance(variacoes, list) else [],
        # Observação por fluxo não cabe num campo de texto: fica só no JSON.
        "obs": obs if isinstance(obs, str) else None,
        "obs_por_fluxo": isinstance(obs, dict),
        "params_por_fluxo": sorted((card.get("params_por_fluxo") or {}).keys())
        if isinstance(card.get("params_por_fluxo"), dict) else [],
    }


def _object_from_pairs(raw: Any, where: str) -> dict[str, Any]:
    if not isinstance(raw, list):
        raise InvalidInputError(f"{where} precisa ser uma lista de pares chave e valor.")
    result: dict[str, Any] = {}
    for pair in raw:
        if not isinstance(pair, dict) or "key" not in pair or "value" not in pair:
            raise InvalidInputError(f"{where}: cada item precisa ter key e value.")
        key = pair["key"].strip() if isinstance(pair["key"], str) else ""
        if not key:
            raise InvalidInputError(f"{where}: há um parâmetro sem nome.")
        if key in result:
            raise InvalidInputError(f"{where}: o parâmetro {key!r} aparece duas vezes.")
        result[key] = pair["value"]
    return result


def edited_card(raw: object, original: dict[str, Any], number: int) -> dict[str, Any]:
    """Aplica o formulário sobre o card original, sem tocar no que ele não mostra."""
    where = f"card {number}"
    if not isinstance(raw, dict):
        raise InvalidInputError(f"{where}: o card editado precisa ser um objeto.")
    card = dict(original)
    for field_name in ("secao", "titulo", "evento"):
        if field_name not in raw:
            continue
        value = raw[field_name]
        if value is not None and not isinstance(value, str):
            raise InvalidInputError(f"{where}: '{field_name}' precisa ser texto.")
        text = (value or "").strip()
        if text:
            card[field_name] = text
        elif field_name == "evento":
            raise InvalidInputError(f"{where}: o evento não pode ficar vazio.")
        else:
            card.pop(field_name, None)
    if "params" in raw:
        card["params"] = _object_from_pairs(raw["params"], f"{where}.params")
    if "variacoes" in raw:
        if not isinstance(raw["variacoes"], list):
            raise InvalidInputError(f"{where}: 'variacoes' precisa ser uma lista.")
        variacoes = [
            _object_from_pairs(v, f"{where}.variacoes[{i}]") for i, v in enumerate(raw["variacoes"], 1)
        ]
        variacoes = [v for v in variacoes if v]
        if variacoes:
            card["variacoes"] = variacoes
        else:
            card.pop("variacoes", None)
    if "obs" in raw and not isinstance(original.get("obs"), dict):
        obs = raw["obs"]
        if obs is not None and not isinstance(obs, str):
            raise InvalidInputError(f"{where}: 'obs' precisa ser texto.")
        if obs and obs.strip():
            card["obs"] = obs.strip()
        else:
            card.pop("obs", None)
    return card


def validate_spec_destination(raw: object) -> Path:
    """Caminho de gravação do rascunho: `.json`, e nunca por cima de outro arquivo."""
    if not isinstance(raw, str) or not raw.strip():
        raise InvalidInputError("Informe onde gravar o rascunho da spec.")
    path = Path(raw.strip()).expanduser().resolve()
    if path.suffix.lower() != ".json":
        raise InvalidInputError(f"O rascunho da spec precisa terminar em .json: {path.name}")
    return unique_path(path)


def _print_paths(spec: SpecTemplate) -> list[str | None]:
    """Caminho do print de cada card, quando o arquivo existe. Um card tem várias
    variações: o disco é consultado uma vez por card, e não uma por variação."""
    prints_dir = Path(spec.prints_dir) if spec.prints_dir else None
    out: list[str | None] = []
    for card in spec.cards:
        path = prints_dir / card.print_name if prints_dir and card.print_name else None
        out.append(str(path) if path and path.is_file() else None)
    return out


def _matched_payload(event: TagEvent | None) -> dict[str, Any] | None:
    if event is None:
        return None
    return {
        "id": event.id if isinstance(event.id, int) and not isinstance(event.id, bool) else None,
        "time": event.time_str,
        "event_name": event.event_name,
        "params": event.params,
    }


EXPORT_INFO_FIELDS: tuple[tuple[str, str], ...] = (
    ("versao", "versão"),
    ("conta", "conta"),
    ("cooperativa", "cooperativa"),
    ("codigo_usuario", "usuário"),
)


def export_info(info: object) -> list[tuple[str, str]]:
    """Valida os dados opcionais da exportação: pares (rótulo, valor) preenchidos."""
    if info is None:
        return []
    if not isinstance(info, dict):
        raise InvalidInputError("info precisa ser um objeto.")
    pares = []
    for key, label in EXPORT_INFO_FIELDS:
        value = info.get(key)
        if value is None:
            continue
        if not isinstance(value, str):
            raise InvalidInputError(f"info.{key} precisa ser texto.")
        value = value.strip()[:120]
        if value:
            pares.append((label, value))
    return pares


MAX_OCR_LINES_PER_PRINT = 2000
MAX_OCR_TEXT = 2000


def _given_ocr_lines(raw: object, images: list[Path]) -> dict[str, list[OcrLine]]:
    """Valida o OCR que veio do app e o casa com os prints da pasta.

    A chave pode ser o caminho (sem diferença de maiúsculas, para o Windows) ou
    só o nome do arquivo. Print sem entrada é erro: o card sairia vazio.
    """
    if not isinstance(raw, dict):
        raise InvalidInputError("ocr_lines precisa ser um objeto {print: [linhas]}.")
    por_chave: dict[str, object] = {}
    for chave, valor in raw.items():
        if not isinstance(chave, str):
            raise InvalidInputError("ocr_lines: as chaves são os caminhos dos prints.")
        por_chave[chave.replace("\\", "/").lower()] = valor
        por_chave.setdefault(Path(chave).name.lower(), valor)
    out: dict[str, list[OcrLine]] = {}
    for imagem in images:
        valor = por_chave.get(str(imagem).replace("\\", "/").lower(), por_chave.get(imagem.name.lower()))
        if valor is None:
            raise InvalidInputError(f"ocr_lines não traz o texto de {imagem.name}.")
        if not isinstance(valor, list) or len(valor) > MAX_OCR_LINES_PER_PRINT:
            raise InvalidInputError(f"ocr_lines de {imagem.name} precisa ser uma lista de até {MAX_OCR_LINES_PER_PRINT} linhas.")
        linhas = []
        for item in valor:
            try:
                linha = OcrLine(t=str(item["t"])[:MAX_OCR_TEXT], x=float(item["x"]), y=float(item["y"]),
                                w=float(item["w"]), h=float(item["h"]), c=float(item.get("c", 1.0)))
            except (KeyError, TypeError, ValueError) as exc:
                raise InvalidInputError(f"Linha de OCR inválida em {imagem.name}: use t, x, y, w, h e c.") from exc
            if not all(0.0 <= v <= 1.0 for v in (linha.x, linha.y, linha.w, linha.h, linha.c)):
                raise InvalidInputError(f"Linha de OCR fora de 0 a 1 em {imagem.name}: a caixa é normalizada.")
            linhas.append(linha)
        out[str(imagem)] = linhas
    return out
