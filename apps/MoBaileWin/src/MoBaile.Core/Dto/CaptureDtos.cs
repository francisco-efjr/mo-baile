namespace MoBaile.Core.Dto;

// Gravação de tela (recording.*), escuta passiva (passive.*) e emuladores (emulators.*).
// Contrato em docs/PROTOCOLO_RPC.md; espelha EngineDTO do Mac.

/// <summary><c>recording.start</c> e <c>recording.status</c>.</summary>
public sealed record RecordingState
{
    public bool Recording { get; init; }
    public string? Path { get; init; }
    public string? Platform { get; init; }

    /// <summary>Só no start: o <c>screenrecord</c> do Android para sozinho neste limite.</summary>
    public int? LimitS { get; init; }

    /// <summary>Só no status: segundos desde o início.</summary>
    public double ElapsedS { get; init; }
}

/// <summary><c>recording.stop</c>.</summary>
public sealed record RecordingResult
{
    public bool Recording { get; init; }
    public string? Path { get; init; }
    public long SizeBytes { get; init; }
    public double DurationS { get; init; }
}

/// <summary><c>passive.start</c> / <c>passive.stop</c> / <c>passive.status</c>.</summary>
public sealed record PassiveState
{
    public bool Listening { get; init; }
    public string? Platform { get; init; }

    /// <summary>Largura e altura da tela que o motor usa para converter o toque.</summary>
    public IReadOnlyList<int> Screen { get; init; } = [];
}

/// <summary>Parâmetros do <c>passive.skipped</c>.</summary>
public sealed record PassiveSkipped
{
    public double X { get; init; }
    public double Y { get; init; }
    public string Reason { get; init; } = string.Empty;
}

/// <summary>Parâmetros do <c>passive.text</c>.</summary>
public sealed record PassiveText
{
    public string? Field { get; init; }
    public string Text { get; init; } = string.Empty;
}

/// <summary><c>emulators.list</c>.</summary>
public sealed record AvdList
{
    public IReadOnlyList<string> Avds { get; init; } = [];
}

/// <summary><c>emulators.boot</c>.</summary>
public sealed record AvdBootResult
{
    public string Name { get; init; } = string.Empty;
    public bool Starting { get; init; }
}
