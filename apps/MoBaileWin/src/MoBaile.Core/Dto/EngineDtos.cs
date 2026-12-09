using System.Text.Json;

namespace MoBaile.Core.Dto;

// DTOs do contrato (docs/PROTOCOLO_RPC.md), lidos em snake_case por
// EngineJson. Campo novo do motor é ignorado; campo que falta fica com o
// padrão daqui. A suíte EngineContractTests decodifica as fixtures que o
// próprio motor gera (make fixtures): renomear um campo no Python quebra lá.

public sealed record MethodSpec
{
    public string Lane { get; init; } = "fast";
    public double TimeoutS { get; init; }
    public bool Progress { get; init; }
}

public sealed record HelloResult
{
    public int ProtocolVersion { get; init; }
    public string EngineVersion { get; init; } = string.Empty;
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyDictionary<string, MethodSpec> Methods { get; init; } = new Dictionary<string, MethodSpec>();
    public IReadOnlyList<string> Notifications { get; init; } = [];
    public string? LogPath { get; init; }
}

public sealed record DeviceInfo
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Platform { get; init; } = "android";
    public string State { get; init; } = string.Empty;
    public bool Ready { get; init; }
}

public sealed record DeviceList
{
    public IReadOnlyList<DeviceInfo> Devices { get; init; } = [];
}

public sealed record SelectedDevice
{
    public string Platform { get; init; } = "android";
    public string? DeviceId { get; init; }
}

public sealed record DeviceChanged
{
    public string Platform { get; init; } = "android";
    public string? DeviceId { get; init; }
}

// ------------------------------------------------------------------ Início

public sealed record PythonInfo
{
    public string? Version { get; init; }
    public string? Path { get; init; }
}

public sealed record PendingBlock
{
    public string Area { get; init; } = string.Empty;
    public string? Platform { get; init; }
    public string Effect { get; init; } = string.Empty;
}

public sealed record PendingItem
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Install { get; init; }
    public string? Link { get; init; }
    public IReadOnlyList<PendingBlock> Blocks { get; init; } = [];
}

public sealed record EnvironmentSummary
{
    public int Ready { get; init; }
    public int Total { get; init; }
    public IReadOnlyList<PendingItem> Pending { get; init; } = [];
}

public sealed record PlatformCard
{
    public string Platform { get; init; } = string.Empty;
    public bool Ready { get; init; }
    public IReadOnlyList<string> Found { get; init; } = [];
    public IReadOnlyList<string> Missing { get; init; } = [];
    public string? Install { get; init; }
    public string? Link { get; init; }
}

public sealed record TargetCapabilities
{
    public bool Mirror { get; init; }
    public bool Tap { get; init; }
    public bool Record { get; init; }
}

public sealed record HomeTarget
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public bool Running { get; init; }
    public bool Connected { get; init; }
    public TargetCapabilities Capabilities { get; init; } = new();
    public IReadOnlyList<string> BlockedBy { get; init; } = [];

    /// <summary>Tipo do alvo em português para o cartão do Início.</summary>
    public string KindLabel => Kind.ToLowerInvariant() switch
    {
        "physical" => "iPhone por cabo",
        "simulator" => "simulador",
        "emulator" => "emulador",
        "device" => "aparelho por cabo",
        _ => Kind,
    };
}

public sealed record RecentItem
{
    public string Kind { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string Path { get; init; } = string.Empty;
    public double At { get; init; }
}

public sealed record WhatsNew
{
    public string Version { get; init; } = string.Empty;
    public IReadOnlyList<string> Items { get; init; } = [];
}

public sealed record HomeSummary
{
    public string State { get; init; } = "daily";
    public PythonInfo Python { get; init; } = new();
    public EnvironmentSummary Environment { get; init; } = new();
    public IReadOnlyList<PlatformCard> Platforms { get; init; } = [];
    public string? SuggestedPlatform { get; init; }
    public IReadOnlyList<HomeTarget> Targets { get; init; } = [];
    public IReadOnlyList<RecentItem> Recent { get; init; } = [];
    public WhatsNew? WhatsNew { get; init; }
}

// ------------------------------------------------------------------ Ambiente

public sealed record SetupComponent
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    /// <summary><c>ok</c>, <c>warn</c>, <c>off</c> ou <c>error</c>.</summary>
    public string State { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public bool Required { get; init; }
    public string? Install { get; init; }
    public string? Link { get; init; }
    public string? NeededFor { get; init; }
}

public sealed record SetupGroup
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<SetupComponent> Components { get; init; } = [];
}

public sealed record SetupNextStep
{
    public string Component { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string? Install { get; init; }
    public string? Link { get; init; }
}

public sealed record SetupCheck
{
    public string System { get; init; } = string.Empty;
    public PythonInfo Python { get; init; } = new();
    public IReadOnlyList<SetupGroup> Groups { get; init; } = [];
    public int Pending { get; init; }
    public SetupNextStep? NextStep { get; init; }
}

// ------------------------------------------------------------------ Espelho e hierarquia

public sealed record StreamFrame
{
    public string Format { get; init; } = "jpeg";
    public string? ImageBase64 { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int SourceWidth { get; init; }
    public int SourceHeight { get; init; }
    public string? DeviceId { get; init; }
    public double Fps { get; init; }
}

public sealed record StreamStarted
{
    public double Fps { get; init; }
    public int MaxWidth { get; init; }
    public string Format { get; init; } = "jpeg";
    public string? Profile { get; init; }
    public string? Source { get; init; }
}

public sealed record ScreenSize
{
    public int Width { get; init; }
    public int Height { get; init; }
}

public sealed record UiElement
{
    public string Tag { get; init; } = string.Empty;
    public string ClassName { get; init; } = string.Empty;
    public string ResourceId { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string ContentDesc { get; init; } = string.Empty;
    public bool Clickable { get; init; }
    /// <summary><c>[esquerda, topo, direita, base]</c> em pixels do aparelho.</summary>
    public IReadOnlyList<int> Bounds { get; init; } = [];
    public long Area { get; init; }
    public string Package { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public int Depth { get; init; }
    public int? ParentIdx { get; init; }
    public string ChipType { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
}

public sealed record HierarchyDump
{
    public int Count { get; init; }
    public IReadOnlyList<UiElement> Elements { get; init; } = [];
}

public sealed record ElementAt
{
    public UiElement? Element { get; init; }
}

public sealed record OkResult
{
    public bool Ok { get; init; }
}

// ------------------------------------------------------------------ Analytics

public sealed record AnalyticsEvent
{
    public long Id { get; init; }
    public string Time { get; init; } = string.Empty;
    public double Timestamp { get; init; }
    public string Platform { get; init; } = string.Empty;
    public string Tag { get; init; } = string.Empty;
    public string EventName { get; init; } = string.Empty;
    /// <summary>Valor de cada parâmetro como veio: texto, número, booleano ou a lista de <c>items</c>.</summary>
    public IReadOnlyDictionary<string, JsonElement> Params { get; init; } = new Dictionary<string, JsonElement>();
    public string? RawLog { get; init; }
}

public sealed record AnalyticsEvents
{
    public IReadOnlyList<AnalyticsEvent> Events { get; init; } = [];
}

public sealed record AnalyticsStarted
{
    public bool Running { get; init; }
    public string? Source { get; init; }
    public string? DeviceId { get; init; }
}

// ------------------------------------------------------------------ Relatório

public sealed record FlowLabel
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
}

public sealed record ReportSpec
{
    public string Path { get; init; } = string.Empty;
    public string Projeto { get; init; } = string.Empty;
    public string? VersaoEspecificacao { get; init; }
    public string Plataforma { get; init; } = string.Empty;
    public string? PrintsDir { get; init; }
    public bool PrintsDirExists { get; init; }
    public IReadOnlyList<FlowLabel> Fluxos { get; init; } = [];
    public int Cards { get; init; }
    public int Variants { get; init; }
    public IReadOnlyList<string> Sections { get; init; } = [];
}

public sealed record LogStats
{
    public int TotalLidos { get; init; }
    public int DaPlataforma { get; init; }
    public int Duplicados { get; init; }
    public int Uteis { get; init; }
}

public sealed record AuditSummary
{
    public int Total { get; init; }
    public int Ok { get; init; }
    public int Divergent { get; init; }
    public int Missing { get; init; }
    public double ComplianceRate { get; init; }
    public int Extras { get; init; }
    public int Alerts { get; init; }
}

public sealed record AuditCheck
{
    public string Field { get; init; } = string.Empty;
    public JsonElement Expected { get; init; }
    public JsonElement Obtained { get; init; }
    public bool Ok { get; init; }
}

public sealed record AuditResult
{
    public int Id { get; init; }
    public int CardIndex { get; init; }
    public string Section { get; init; } = string.Empty;
    public string CardTitle { get; init; } = string.Empty;
    public string? Flow { get; init; }
    public string? FlowLabel { get; init; }
    public string Event { get; init; } = string.Empty;
    public string Variation { get; init; } = string.Empty;
    /// <summary><c>ok</c>, <c>error</c> ou <c>missing</c>.</summary>
    public string Status { get; init; } = string.Empty;
    public IReadOnlyList<AuditCheck> Checks { get; init; } = [];
    public int Occurrences { get; init; }
    public string? Note { get; init; }
    public string Divergences { get; init; } = string.Empty;
}

public sealed record AuditOther
{
    public string Event { get; init; } = string.Empty;
    public string? Screen { get; init; }
    public string? FlowName { get; init; }
    public string? Component { get; init; }
    public string? Detail { get; init; }
    public int Count { get; init; }
}

public sealed record AuditReport
{
    public ReportSpec Spec { get; init; } = new();
    public string Platform { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string? LogPath { get; init; }
    public LogStats LogStats { get; init; } = new();
    public AuditSummary Summary { get; init; } = new();
    public IReadOnlyList<AuditResult> Results { get; init; } = [];
    public IReadOnlyList<AuditOther> Extras { get; init; } = [];
    public IReadOnlyList<AuditOther> Alerts { get; init; } = [];
    public string? Observations { get; init; }
    public string Markdown { get; init; } = string.Empty;
    public string Tsv { get; init; } = string.Empty;
}

public sealed record ExportedFile
{
    public string Kind { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public long Bytes { get; init; }
}

public sealed record ReportExport
{
    public string Directory { get; init; } = string.Empty;
    public IReadOnlyList<ExportedFile> Files { get; init; } = [];
}

// ------------------------------------------------------------------ iPhone por cabo (ADR 0010)

/// <summary><c>wda.status</c>: o WDA e, no iPhone físico, o lançador e a assinatura.</summary>
public sealed record WdaStatus
{
    public bool WdaRunning { get; init; }
    public string? LauncherPhase { get; init; }
    public string? LauncherError { get; init; }
    public int? SignatureDaysLeft { get; init; }
    public bool SignatureWarning { get; init; }
}

/// <summary><c>wda.start</c> no iPhone físico.</summary>
public sealed record WdaStarted
{
    public string? Udid { get; init; }
    public string? Message { get; init; }
    public string? Tool { get; init; }
    public bool WdaRunning { get; init; }
    public int? SignatureDaysLeft { get; init; }
    public bool SignatureWarning { get; init; }
}

/// <summary>Parâmetros de <c>$/progress</c>.</summary>
public sealed record ProgressNotice
{
    public System.Text.Json.JsonElement Token { get; init; }
    public string Message { get; init; } = string.Empty;
    public double? Percent { get; init; }
}

/// <summary>Uma conexão vista pelo <c>pcapd</c> do iPhone.</summary>
public sealed record PcapConnection
{
    public long Id { get; init; }
    public string? Transport { get; init; }
    public string? Kind { get; init; }
    public string? Host { get; init; }
    public string? Sni { get; init; }
    public string? DnsName { get; init; }
    public string? Ip { get; init; }
    public int? Port { get; init; }
    public string? Process { get; init; }
    public int? Pid { get; init; }
    public double? FirstSeen { get; init; }
    public double? LastSeen { get; init; }
    public long BytesUp { get; init; }
    public long BytesDown { get; init; }
    public long Packets { get; init; }
    public bool Closed { get; init; }
}

/// <summary>Um nome resolvido por DNS durante a captura.</summary>
public sealed record PcapDns
{
    public string Name { get; init; } = string.Empty;
    public int Count { get; init; }
    public IReadOnlyList<string> Answers { get; init; } = [];
    public string? Process { get; init; }
    public double? LastSeen { get; init; }
}

/// <summary>Estado de <c>ios_pcap.start</c>, <c>ios_pcap.stop</c> e <c>ios_pcap.summary</c>.</summary>
public sealed record PcapState
{
    public bool Running { get; init; }
    public string? DeviceId { get; init; }
    public string? File { get; init; }
    public string? ProcessFilter { get; init; }
    public long Packets { get; init; }
    public long Bytes { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<PcapConnection> Connections { get; init; } = [];
    public IReadOnlyList<PcapDns> Dns { get; init; } = [];
}

/// <summary><c>stream.error</c>: o stream do aparelho falhou; <c>message</c> já vem em português.</summary>
public sealed record StreamErrorNotice
{
    public string? DeviceId { get; init; }
    public string Message { get; init; } = string.Empty;
}

// ------------------------------------------------------------------ scrcpy embutido (Tela do aparelho)

/// <summary><c>scrcpy.status</c>.</summary>
public sealed record ScrcpyStatus
{
    public bool Available { get; init; }
    public bool Running { get; init; }
}

/// <summary><c>scrcpy.start</c> com <c>embed: true</c>: a janela sem borda, fora da tela, com título único.</summary>
public sealed record ScrcpyStarted
{
    public bool Started { get; init; }
    public bool Running { get; init; }
    public string? DeviceId { get; init; }
    public int Pid { get; init; }
    public string? WindowTitle { get; init; }
    public bool Embed { get; init; }
    public bool Control { get; init; }
}

/// <summary><c>scrcpy.exited</c>: o scrcpy fechou sozinho; <c>message</c> já vem em português.</summary>
public sealed record ScrcpyExited
{
    public string? DeviceId { get; init; }
    public string Message { get; init; } = string.Empty;
}

/// <summary>Resposta do <c>airplay.start</c>: o receptor AirPlay (sem fio) do iPhone.</summary>
public sealed record AirPlayStarted
{
    public bool Available { get; init; } = true;
    public System.Text.Json.JsonElement? Bonjour { get; init; }
    public bool Running { get; init; }
    public bool Connected { get; init; }
    public bool Streaming { get; init; }
    public string? Client { get; init; }

    /// <summary>Título da janela de vídeo do receptor ("Direct3D11 renderer" no UxPlay).</summary>
    public string? WindowTitle { get; init; }
    public string Name { get; init; } = string.Empty;

    /// <summary>Código que o iPhone pede na primeira conexão (texto: pode ter zero à esquerda).</summary>
    public System.Text.Json.JsonElement? Pin { get; init; }

    /// <summary>O código como texto, venha ele como texto ou número.</summary>
    public string? PinText => Pin is { } pin && pin.ValueKind is not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined)
        ? MoBaile.Core.Engine.EngineJson.Display(pin)
        : null;

    public int Pid { get; init; }
    public System.Text.Json.JsonElement? Ports { get; init; }
}

/// <summary>Notificação <c>airplay.connected</c>.</summary>
public sealed record AirPlayConnected
{
    public string? Client { get; init; }
}

/// <summary>Notificação <c>airplay.streaming</c>: o vídeo começou e a janela do receptor existe.</summary>
public sealed record AirPlayStreaming
{
    public string? Client { get; init; }
    public string? WindowTitle { get; init; }
    public int Pid { get; init; }
}

/// <summary>Notificação <c>airplay.exited</c>: o receptor fechou sozinho.</summary>
public sealed record AirPlayExited
{
    public string Message { get; init; } = string.Empty;
}

/// <summary>Resposta do <c>ios_screen.snapshot</c>: uma captura do iPhone por cabo.</summary>
public sealed record IosSnapshot
{
    public string Format { get; init; } = "png";
    public string ImageBase64 { get; init; } = string.Empty;
    public int Width { get; init; }
    public int Height { get; init; }
}
