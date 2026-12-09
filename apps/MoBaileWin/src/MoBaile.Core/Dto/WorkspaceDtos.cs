namespace MoBaile.Core.Dto;

// Page Objects: codegen.* (gravar passo, passos, salvar) e workspace.* (árvore Projeto).
// Contrato em docs/PROTOCOLO_RPC.md; espelha EngineDTO+Workspace.swift do Mac.

/// <summary>Resposta do <c>codegen.record</c>.</summary>
public sealed record CodegenRecordResult
{
    public string VarName { get; init; } = string.Empty;

    /// <summary>A linha do arquivo de localizadores.</summary>
    public string ObjectCode { get; init; } = string.Empty;

    /// <summary>O bloco da ação no arquivo de páginas.</summary>
    public string ActionCode { get; init; } = string.Empty;
    public UiElement? Element { get; init; }
    public int StepCount { get; init; }
    public int? StepNum { get; init; }

    /// <summary>id, xpath ou position (a estratégia que valeu).</summary>
    public string? Strategy { get; init; }

    /// <summary>No modo auto: os candidatos, do mais robusto ao menos.</summary>
    public IReadOnlyList<LocatorCandidate> Alternatives { get; init; } = [];
}

public sealed record LocatorCandidate
{
    public string Strategy { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
    public int Matches { get; init; }
    public string Why { get; init; } = string.Empty;
}

/// <summary>Um passo gravado (<c>codegen.steps</c>).</summary>
public sealed record CodegenStep
{
    public int StepNum { get; init; }
    public string ActionType { get; init; } = string.Empty;
    public string VarName { get; init; } = string.Empty;
    public string ElementName { get; init; } = string.Empty;
    public string ClassName { get; init; } = string.Empty;
    public string Strategy { get; init; } = string.Empty;
    public string LocatorValue { get; init; } = string.Empty;
    public IReadOnlyList<int> Coords { get; init; } = [];

    public string ActionLabel => ActionType == "input" ? "Digitar" : "Tocar";

    public string ElementLabel => string.IsNullOrEmpty(ElementName) ? VarName : ElementName;

    public string StrategyLabel => LocatorStrategies.Label(Strategy);

    /// <summary>O seletor, ou as coordenadas no passo por posição.</summary>
    public string SelectorLabel => Strategy == "position" && Coords.Count == 2
        ? $"({Coords[0]}, {Coords[1]})"
        : LocatorValue; // o texto digitado nunca aparece na tela
}

public sealed record CodegenStepList
{
    public IReadOnlyList<CodegenStep> Steps { get; init; } = [];
}

/// <summary>Resposta do <c>codegen.save</c>.</summary>
public sealed record CodegenSaved
{
    public bool Saved { get; init; }
    public IReadOnlyList<string> Paths { get; init; } = [];
    public string Directory { get; init; } = string.Empty;
}

/// <summary>Só o que esta tela usa do <c>engine.info</c>.</summary>
public sealed record PageObjectsInfo
{
    public string? Version { get; init; }

    /// <summary>Nome dos arquivos do Page Object (<c>pages/&lt;chave&gt;.py</c>).</summary>
    public string? PageObjectsKey { get; init; }
}

public sealed record WorkspaceTree
{
    public string Root { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool Exists { get; init; }
    public IReadOnlyList<WorkspaceNode> Nodes { get; init; } = [];
    public bool Truncated { get; init; }
}

public sealed record WorkspaceNode
{
    public string Name { get; init; } = string.Empty;

    /// <summary>Relativo à pasta de trabalho, com barra normal (<c>pages/tela.py</c>).</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>dir ou file.</summary>
    public string Kind { get; init; } = "file";
    public IReadOnlyList<WorkspaceNode>? Children { get; init; }
    public string? Error { get; init; }

    public bool IsDirectory => Kind == "dir";

    public IReadOnlyList<WorkspaceNode> Items => Children ?? [];
}

/// <summary>Resposta do <c>workspace.read</c>: texto sempre com <c>\n</c>.</summary>
public sealed record WorkspaceFile
{
    public string Path { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string Encoding { get; init; } = "UTF-8";

    /// <summary>LF, CRLF ou CR: volta igual na gravação.</summary>
    public string LineSeparator { get; init; } = "LF";
    public bool Bom { get; init; }
    public bool ReadOnly { get; init; }
    public long Size { get; init; }
    public long? MtimeNs { get; init; }
}

public sealed record WorkspaceWrite
{
    public string Path { get; init; } = string.Empty;
    public bool Saved { get; init; }
    public long Bytes { get; init; }
    public long? MtimeNs { get; init; }
}

/// <summary>Estratégias de seletor, com o nome do motor e o da tela.</summary>
public static class LocatorStrategies
{
    /// <summary>Na ordem do seletor da tela; "position" é o "Coords" do Mac.</summary>
    public static IReadOnlyList<string> All { get; } = ["auto", "id", "xpath", "position"];

    public static string Label(string strategy) => strategy switch
    {
        "auto" => "Auto (o mais robusto)",
        "id" => "ID",
        "accessibility_id" => "Acessibilidade",
        "xpath" => "XPath",
        "position" => "Coordenadas",
        "text" => "Texto",
        _ => strategy,
    };
}
