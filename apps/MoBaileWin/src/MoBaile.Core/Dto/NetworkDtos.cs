namespace MoBaile.Core.Dto;

// Rede HTTP (proxy.*, netlog.*): os mesmos campos do EngineDTO.swift do Mac.
// Lidos em snake_case por EngineJson; campo novo do motor é ignorado.

/// <summary>
/// Uma requisição observada (<c>proxy.event</c> e itens de <c>proxy.events</c>).
/// Os corpos já chegam truncados e redigidos pelo motor.
/// </summary>
public sealed record ProxyEvent
{
    public long Id { get; init; }
    public double Timestamp { get; init; }
    public string Time { get; init; } = string.Empty;
    public string Method { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public int StatusCode { get; init; }
    public string StatusText { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> RequestHeaders { get; init; } = new Dictionary<string, string>();
    public string RequestBody { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> ResponseHeaders { get; init; } = new Dictionary<string, string>();
    public string ResponseBody { get; init; } = string.Empty;
    public double DurationMs { get; init; }
    public string Protocol { get; init; } = "HTTP/1.1";
    public bool IsTunnel { get; init; }
    public string? Error { get; init; }
    public long RequestBytes { get; init; }
    public long ResponseBytes { get; init; }
    public bool BodyTruncated { get; init; }
}

/// <summary><c>proxy.events</c>: histórico recente.</summary>
public sealed record ProxyEventList
{
    public IReadOnlyList<ProxyEvent> Events { get; init; } = [];
    public int Total { get; init; }
}

/// <summary><c>proxy.start</c> / <c>proxy.stop</c>.</summary>
public sealed record ProxyState
{
    public bool Running { get; init; }
    public bool? Started { get; init; }
    public bool? DeviceConfigured { get; init; }
}

/// <summary><c>netlog.start</c> / <c>netlog.stop</c>: tráfego do app em debug, sem proxy.</summary>
public sealed record NetlogState
{
    public bool Running { get; init; }
    public string? DeviceId { get; init; }
    public string? RawLog { get; init; }

    /// <summary><c>cfnetwork</c> (iPhone) ou <c>okhttp_logcat</c> (Android).</summary>
    public string? Source { get; init; }
}

/// <summary>Uma causa provável do <c>proxy.diagnose</c>.</summary>
public sealed record DiagnosisCause
{
    public string Code { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string Fix { get; init; } = string.Empty;
}

/// <summary><c>proxy.diagnose</c>: "por que não vejo tráfego?".</summary>
public sealed record TrafficDiagnosis
{
    public string? Platform { get; init; }
    public bool ProxyRunning { get; init; }
    public bool? DeviceConfigured { get; init; }
    public bool NetlogRunning { get; init; }
    public int RequestsTotal { get; init; }
    public int TunnelsTotal { get; init; }
    public int TunnelsFailed { get; init; }
    public int TunnelsActive { get; init; }
    public double? LastEventAgeS { get; init; }
    public IReadOnlyList<DiagnosisCause> Causes { get; init; } = [];
}
