namespace MoBaile.Core.Dto;

// Execução de fluxo (flow.*, codegen.steps): os mesmos campos do EngineDTO.swift.

/// <summary>Um passo gravado (<c>codegen.steps</c>).</summary>
public sealed record RecordedStep
{
    public int StepNum { get; init; }
    public double? RecordedAt { get; init; }
    public string ActionType { get; init; } = string.Empty;
    public string VarName { get; init; } = string.Empty;
    public string ElementName { get; init; } = string.Empty;
    public string ClassName { get; init; } = string.Empty;

    /// <summary><c>id</c>, <c>xpath</c> ou <c>position</c> (coordenada).</summary>
    public string Strategy { get; init; } = string.Empty;
    public string LocatorValue { get; init; } = string.Empty;
    public IReadOnlyList<double> Coords { get; init; } = [];

    /// <summary>Texto digitado: fica só em memória e nunca aparece na tela.</summary>
    public string? InputText { get; init; }
    public string Package { get; init; } = string.Empty;
    public string Platform { get; init; } = "android";
}

public sealed record RecordedStepList
{
    public IReadOnlyList<RecordedStep> Steps { get; init; } = [];
}

/// <summary><c>flow.run</c>.</summary>
public sealed record FlowRunStarted
{
    public bool Running { get; init; }
    public int Steps { get; init; }

    /// <summary><c>locator</c> (padrão no Android) ou <c>coordinates</c> (o único no iOS).</summary>
    public string? Runner { get; init; }
    public string? Script { get; init; }
}

/// <summary><c>flow.maestro_run</c> e <c>flow.maestro_check</c>: o resumo do flow.</summary>
public sealed record MaestroFlowSummary
{
    public bool Running { get; init; }
    public bool Valid { get; init; }
    public string? AppId { get; init; }
    public string? Name { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Steps { get; init; } = [];
}

/// <summary><c>flow.maestro_export</c>.</summary>
public sealed record MaestroExport
{
    public string Yaml { get; init; } = string.Empty;

    /// <summary>Texto digitado vira <c>${VARIAVEL}</c>: o flow pede estas em <c>env</c>.</summary>
    public IReadOnlyList<string> Variables { get; init; } = [];
    public int Steps { get; init; }
    public string? Path { get; init; }
}

/// <summary><c>flow.status</c>.</summary>
public sealed record FlowStatus
{
    public bool Running { get; init; }
    public bool Cancelled { get; init; }
}

/// <summary><c>flow.step</c>: começou o passo <c>index</c> (a partir de 1) de <c>total</c>.</summary>
public sealed record FlowStepNotice
{
    public int Index { get; init; }
    public int Total { get; init; }
}

/// <summary><c>flow.log</c>: uma linha da saída do runner.</summary>
public sealed record FlowLogNotice
{
    public string Line { get; init; } = string.Empty;
}

/// <summary><c>flow.finished</c>. Sem <c>cancelled</c> (motor anterior à 3.12), vale falso.</summary>
public sealed record FlowFinishedNotice
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public bool Cancelled { get; init; }
}
