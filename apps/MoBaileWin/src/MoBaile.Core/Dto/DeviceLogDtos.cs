namespace MoBaile.Core.Dto;

// Logs do aparelho (3.34.0): devlog.*, crash.*, logarchive.collect e bugreport.collect.
// Contrato em docs/PROTOCOLO_RPC.md.

/// <summary>Um registro de log do aparelho (iPhone pelo os_trace/go-ios, Android pelo logcat).</summary>
public sealed record DevLogEntry
{
    public long Seq { get; init; }

    /// <summary>"AAAA-MM-DD HH:MM:SS.mmm", hora do aparelho.</summary>
    public string Time { get; init; } = string.Empty;
    public int? Pid { get; init; }
    public int? Tid { get; init; }
    public string Process { get; init; } = string.Empty;

    /// <summary>debug, info, notice, warning, error ou fault.</summary>
    public string Level { get; init; } = "info";
    public string? Subsystem { get; init; }
    public string? Category { get; init; }

    /// <summary>Tag do Android.</summary>
    public string? Tag { get; init; }
    public string Message { get; init; } = string.Empty;

    /// <summary>Só a hora (sem a data), para a coluna.</summary>
    public string ShortTime => Time.Length >= 23 ? Time[11..23] : Time;

    /// <summary>"SpringBoard[123]".</summary>
    public string ProcessLabel => Pid is { } pid ? $"{Process}[{pid}]" : Process;

    /// <summary>"com.apple.x · categoria" no iPhone; a tag no Android.</summary>
    public string Origin => !string.IsNullOrEmpty(Tag)
        ? Tag
        : string.IsNullOrEmpty(Subsystem)
            ? Category ?? string.Empty
            : string.IsNullOrEmpty(Category) ? Subsystem : $"{Subsystem} · {Category}";

    /// <summary>Mensagem numa linha só (a lista não quebra linha).</summary>
    public string SingleLine => Message.Contains('\n', StringComparison.Ordinal) || Message.Contains('\r', StringComparison.Ordinal)
        ? Message.ReplaceLineEndings(" ⏎ ")
        : Message;

    public string LevelLabel => DevLogLevels.Label(Level);
}

/// <summary>Níveis na ordem (do mais falante ao mais grave) e os nomes em português.</summary>
public static class DevLogLevels
{
    public static IReadOnlyList<string> All { get; } = ["debug", "info", "notice", "warning", "error", "fault"];

    public static string Label(string level) => level switch
    {
        "debug" => "Depuração",
        "info" => "Info",
        "notice" => "Aviso",
        "warning" => "Alerta",
        "error" => "Erro",
        "fault" => "Falha",
        _ => level,
    };

    /// <summary>Posição do nível (para comparar); desconhecido conta como info.</summary>
    public static int Rank(string level)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (All[i] == level)
            {
                return i;
            }
        }

        return 1;
    }
}

public sealed record DevLogStarted
{
    public bool Running { get; init; }
    public string? Platform { get; init; }
    public string? DeviceId { get; init; }

    /// <summary>os_trace, go_ios ou logcat.</summary>
    public string? Source { get; init; }
    public string? StartedAt { get; init; }
}

public sealed record DevLogStoppedResult
{
    public bool Running { get; init; }
    public long Total { get; init; }
}

public sealed record DevLogFilterResult
{
    public IReadOnlyList<DevLogEntry> Entries { get; init; } = [];
    public long Matched { get; init; }
    public long Total { get; init; }
}

public sealed record DevLogStatus
{
    public bool Running { get; init; }
    public string? Platform { get; init; }
    public string? DeviceId { get; init; }
    public string? Source { get; init; }
    public long Total { get; init; }
    public long Matched { get; init; }
    public long Dropped { get; init; }
    public long BufferSize { get; init; }
}

/// <summary>Notificação <c>devlog.entries</c>: lote (até 500, a cada ~250 ms) já filtrado.</summary>
public sealed record DevLogEntriesNotice
{
    public IReadOnlyList<DevLogEntry> Entries { get; init; } = [];
    public long Matched { get; init; }
    public long Total { get; init; }
    public long Dropped { get; init; }
}

/// <summary>Notificação <c>devlog.stopped</c>: a captura caiu sozinha.</summary>
public sealed record DevLogStoppedNotice
{
    public string Message { get; init; } = string.Empty;
}

public sealed record DevLogSaved
{
    public string Path { get; init; } = string.Empty;
    public long Count { get; init; }
    public long Bytes { get; init; }
}

/// <summary>Um relatório de falha no aparelho.</summary>
public sealed record CrashReport
{
    public string Path { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Process { get; init; }
    public long Size { get; init; }
    public string? Modified { get; init; }

    public string SizeLabel => DevLogFormat.Bytes(Size);
}

public sealed record CrashList
{
    public IReadOnlyList<CrashReport> Reports { get; init; } = [];
}

public sealed record CrashPulled
{
    public string Folder { get; init; } = string.Empty;
    public IReadOnlyList<string> Files { get; init; } = [];
}

public sealed record CrashText
{
    public string Name { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public bool Truncated { get; init; }

    /// <summary>ips ou text.</summary>
    public string? Format { get; init; }
}

/// <summary>Resposta do <c>logarchive.collect</c> e do <c>bugreport.collect</c>.</summary>
public sealed record CollectResult
{
    /// <summary>iPhone: pasta .logarchive; Android: o .zip do bug report.</summary>
    public string Path { get; init; } = string.Empty;
    public long Bytes { get; init; }

    /// <summary>iPhone: o arquivo virou registros legíveis (<see cref="JsonlPath"/>).</summary>
    public bool Converted { get; init; }
    public string? JsonlPath { get; init; }
    public long? Count { get; init; }
}

/// <summary>Resposta do <c>devlog.load</c>: um .jsonl aberto na lista no lugar do ao vivo.</summary>
public sealed record DevLogLoaded
{
    public long Total { get; init; }

    /// <summary>"archive".</summary>
    public string? Source { get; init; }
    public IReadOnlyList<DevLogEntry> Entries { get; init; } = [];
}

public static class DevLogFormat
{
    private static readonly System.Globalization.CultureInfo PtBr = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");

    public static string Number(long value) => value.ToString("N0", PtBr);

    public static string Bytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(PtBr, $"{bytes / 1024.0:0.#} KB"),
        < 1024L * 1024 * 1024 => string.Create(PtBr, $"{bytes / (1024.0 * 1024):0.#} MB"),
        _ => string.Create(PtBr, $"{bytes / (1024.0 * 1024 * 1024):0.##} GB"),
    };
}
