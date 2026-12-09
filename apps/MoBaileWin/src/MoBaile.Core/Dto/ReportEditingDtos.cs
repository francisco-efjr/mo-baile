using System.Text.Json;

namespace MoBaile.Core.Dto;

// Paridade com o Mac: origem do tagueamento (analytics.ios_devices) e edição da
// spec no Relatório (report.card[s], report.card[s]_update, report.checklist_export).

/// <summary>Um iPhone por cabo que a escuta de Analytics pode usar.</summary>
public sealed record AnalyticsIosDevice
{
    public string Udid { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string IosVersion { get; init; } = string.Empty;
    public string? Connection { get; init; }

    /// <summary>Motivo de não dar para usar agora (bloqueado, não confiado).</summary>
    public string? Problem { get; init; }
}

/// <summary>Resposta do <c>analytics.ios_devices</c>.</summary>
public sealed record AnalyticsIosDevices
{
    public bool Available { get; init; }
    public IReadOnlyList<AnalyticsIosDevice> Devices { get; init; } = [];
    public string? Hint { get; init; }
}

/// <summary>Par chave e valor de um card, na ordem do card. O valor é o JSON como está.</summary>
public sealed record SpecPair
{
    public string Key { get; init; } = string.Empty;
    public JsonElement Value { get; init; }
}

/// <summary>Um card da spec como está no JSON (<c>report.card</c>, e cada item de <c>report.cards</c>).</summary>
public sealed record ReportCardPayload
{
    public int CardIndex { get; init; }
    public int Cards { get; init; }
    public string? Secao { get; init; }
    public string? Titulo { get; init; }
    public string? Evento { get; init; }
    public string? Print { get; init; }
    public IReadOnlyList<SpecPair> Params { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<SpecPair>> Variacoes { get; init; } = [];
    public string? Obs { get; init; }

    /// <summary>A obs do JSON é um objeto por fluxo: fica só no arquivo.</summary>
    public bool ObsPorFluxo { get; init; }
    public IReadOnlyList<string> ParamsPorFluxo { get; init; } = [];
}

/// <summary>Resposta do <c>report.card_update</c>: a spec relida e o card gravado.</summary>
public sealed record ReportCardUpdated
{
    public ReportSpec? Spec { get; init; }
    public ReportCardPayload? Card { get; init; }
}

/// <summary>A spec inteira para o editor (<c>report.cards</c>, e o retorno do <c>report.cards_update</c>).</summary>
public sealed record ReportCardsPayload
{
    public string Path { get; init; } = string.Empty;
    public string? Projeto { get; init; }

    /// <summary>Validação do motor sobre o que está no disco; nulo quando a spec vale.</summary>
    public string? SpecError { get; init; }
    public string? PrintsDir { get; init; }
    public IReadOnlyList<FlowLabel> Fluxos { get; init; } = [];
    public IReadOnlyList<ReportCardPayload> Cards { get; init; } = [];

    /// <summary>Só no <c>report.cards_update</c>: o resumo relido.</summary>
    public ReportSpec? Spec { get; init; }
}

/// <summary>Um card importado e as dúvidas do OCR sobre ele.</summary>
public sealed record ImportReviewItem
{
    public string Print { get; init; } = string.Empty;
    public string? Event { get; init; }
    public IReadOnlyList<string> Doubts { get; init; } = [];

    public string PrintName => MoBaile.Core.ViewModels.PathText.FileName(Print);

    public string DoubtsText => string.Join("\n", Doubts);
}

/// <summary>Resposta do <c>report.import</c>: o rascunho da spec, a revisão e o checklist.</summary>
public sealed record ReportImportResult
{
    public string SpecPath { get; init; } = string.Empty;
    public string? ReviewPath { get; init; }
    public string? ChecklistPath { get; init; }

    /// <summary>Nulo quando o rascunho ainda não valida (veja <see cref="SpecError"/>).</summary>
    public ReportSpec? Spec { get; init; }
    public string? SpecError { get; init; }
    public IReadOnlyList<ImportReviewItem> Review { get; init; } = [];
    public int DoubtsTotal { get; init; }
}

/// <summary>Resposta do <c>report.checklist_export</c>.</summary>
public sealed record ChecklistExport
{
    public string Path { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public long Bytes { get; init; }
    public int Total { get; init; }
    public int Done { get; init; }
}
