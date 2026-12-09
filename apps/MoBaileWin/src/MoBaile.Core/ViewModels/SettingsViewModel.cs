using System.ComponentModel;
using System.Text;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary><c>engine.info</c>: caminhos e ferramentas que o motor achou.</summary>
public sealed record EngineInfo
{
    public string Version { get; init; } = string.Empty;
    public string? Platform { get; init; }
    public string? DeviceId { get; init; }
    public string? AdbPath { get; init; }
    public bool AdbAvailable { get; init; }
    public bool ScrcpyAvailable { get; init; }
    public string? WdaUrl { get; init; }
    public EngineProxyInfo? Proxy { get; init; }
    public string? LogPath { get; init; }
}

public sealed record EngineProxyInfo
{
    public string? Host { get; init; }
    public int Port { get; init; }
    public bool Running { get; init; }
}

/// <summary><c>perf.status</c> (o que importa aos Ajustes).</summary>
public sealed record PerfStatus
{
    public string Profile { get; init; } = string.Empty;
    public string? Reason { get; init; }
    public string Preference { get; init; } = "auto";
}

/// <summary>Um caminho que os Ajustes mostram, com o botão Abrir.</summary>
public sealed record FolderRow(string Label, string Path, string Hint);

/// <summary>Uma ferramenta: achada ou não, e onde.</summary>
public sealed record ToolRow(string Name, bool Available, string Detail)
{
    public string State => Available ? "encontrado" : "não encontrado";

    public string AccessibleName => $"{Name}: {State}. {Detail}";
}

/// <summary>
/// Ajustes no Windows: aparência, animações, padrões das telas, desempenho,
/// pastas, motor e ferramentas, diagnóstico sem telemetria e restaurar padrões.
/// Do Mac ficam de fora o que não existe aqui: paletas de cor do Mac,
/// atualização automática pelo GitHub (o pacote do Windows é outro) e o
/// seletor padrão do Espelho.
/// </summary>
public sealed class SettingsViewModel : PageViewModel
{
    private EngineInfo? _info;
    private PerfStatus? _perf;

    public SettingsViewModel(EngineSession session, AppSettings settings, AppEnvironmentInfo environment)
        : base(session)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Environment = environment ?? throw new ArgumentNullException(nameof(environment));
        session.PropertyChanged += OnSessionChanged;
    }

    public AppSettings Settings { get; }

    public AppEnvironmentInfo Environment { get; }

    public static IReadOnlyList<string> PerfChoices { get; } = ["auto", "completo", "equilibrado", "leve"];

    public static string PerfLabel(string id) => id switch
    {
        "completo" => "Completo",
        "equilibrado" => "Equilibrado",
        "leve" => "Leve",
        _ => "Automático",
    };

    public int ThemeIndex
    {
        get => (int)Settings.Theme;
        set
        {
            if (value is >= 0 and <= 2 && value != (int)Settings.Theme)
            {
                Settings.Theme = (ThemePreference)value;
                OnPropertyChanged();
            }
        }
    }

    public int PerfIndex
    {
        get => Math.Max(0, PerfChoices.ToList().IndexOf(Settings.PerfPreference));
        set
        {
            if (value >= 0 && value < PerfChoices.Count && PerfChoices[value] != Settings.PerfPreference)
            {
                _ = SetPerfPreferenceAsync(PerfChoices[value]);
            }
        }
    }

    public EngineInfo? Info
    {
        get => _info;
        private set
        {
            if (SetProperty(ref _info, value))
            {
                OnPropertyChanged(nameof(Tools));
                OnPropertyChanged(nameof(Folders));
                OnPropertyChanged(nameof(EngineText));
                OnPropertyChanged(nameof(ConnectionText));
            }
        }
    }

    public string PerfText => _perf is { } p
        ? $"Em uso: {PerfLabel(p.Profile)}{(p.Reason is { Length: > 0 } r ? $" · {ReasonText(r)}" : string.Empty)}"
        : "O motor ainda não informou o perfil.";

    public string EngineText => Session.IsReady
        ? $"Motor {Info?.Version ?? Session.EngineVersion} · Python {Environment.PythonPath ?? "não informado"}"
        : Session.StatusMessage ?? "Motor fora do ar.";

    public string ConnectionText => Info is { } i
        ? $"WebDriverAgent: {i.WdaUrl ?? "—"} · proxy {i.Proxy?.Host ?? "—"}:{i.Proxy?.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—"} (mantenha 127.0.0.1)"
        : "motor não conectado";

    public IReadOnlyList<ToolRow> Tools => Info is { } i
        ?
        [
            new ToolRow("adb", i.AdbAvailable, i.AdbAvailable ? i.AdbPath ?? string.Empty : "Instale pelo Ambiente (Android SDK Platform-Tools)."),
            new ToolRow("scrcpy", i.ScrcpyAvailable, i.ScrcpyAvailable ? "Tela do aparelho e vídeo da execução no Android." : "Sem scrcpy, a execução sai sem vídeo."),
            new ToolRow("Python do motor", Environment.PythonPath is not null, Environment.PythonPath ?? "não encontrado"),
        ]
        : [];

    public IReadOnlyList<FolderRow> Folders
    {
        get
        {
            var lista = new List<FolderRow>
            {
                new("Documentos do Mo baile", Environment.DocumentsFolder, "Relatórios, flows exportados, execuções e relatos de problema."),
                new("Logs do app", Environment.AppLogFolder, "app.log: só o que quebrou, sem texto digitado."),
            };
            var motor = Info?.LogPath ?? Session.LogPath;
            if (motor is { Length: > 0 })
            {
                lista.Add(new("Log do motor", System.IO.Path.GetDirectoryName(motor) ?? motor, "engine.log, com as URLs redigidas."));
            }

            lista.Add(new("Preferências", System.IO.Path.GetDirectoryName(Environment.SettingsPath) ?? Environment.SettingsPath, "settings.json com estes Ajustes."));
            return lista;
        }
    }

    public string? Notice { get; private set; }

    public async Task RefreshAsync()
    {
        if (!Session.IsReady)
        {
            Info = null;
            return;
        }

        await GuardAsync(async () =>
        {
            Info = await Session.CallAsync<EngineInfo>("engine.info").ConfigureAwait(true);
            try
            {
                _perf = await Session.CallAsync<PerfStatus>("perf.status").ConfigureAwait(true);
            }
            catch (EngineException)
            {
                _perf = null; // motor sem perfis de desempenho
            }

            OnPropertyChanged(nameof(PerfText));
            OnPropertyChanged(nameof(EngineText));
        }).ConfigureAwait(true);
    }

    /// <summary>Grava a escolha e manda ao motor (quando no ar). O motor decide o perfil em uso.</summary>
    public async Task SetPerfPreferenceAsync(string preference)
    {
        Settings.PerfPreference = preference;
        OnPropertyChanged(nameof(PerfIndex));
        if (!Session.IsReady)
        {
            return;
        }

        await GuardAsync(async () =>
        {
            _perf = await Session.CallAsync<PerfStatus>("perf.set_preference", new Dictionary<string, object?> { ["preference"] = Settings.PerfPreference }).ConfigureAwait(true);
            OnPropertyChanged(nameof(PerfText));
        }).ConfigureAwait(true);
    }

    public void ResetDefaults()
    {
        Settings.Reset();
        OnPropertyChanged(nameof(ThemeIndex));
        OnPropertyChanged(nameof(PerfIndex));
        Notice = "Ajustes de volta ao padrão.";
        OnPropertyChanged(nameof(Notice));
        _ = SetPerfPreferenceAsync("auto");
    }

    /// <summary>Texto para colar num relato: versões e ferramentas, sem nada do usuário (e mascarado).</summary>
    public string DiagnosticsText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Mo baile {Environment.AppVersion} (Windows)");
        sb.AppendLine(Environment.OsDescription);
        sb.AppendLine($"Motor: {Info?.Version ?? Session.EngineVersion ?? "fora do ar"} ({Session.Status})");
        sb.AppendLine($"Python: {Environment.PythonPath ?? "não encontrado"}");
        foreach (var t in Tools)
        {
            sb.AppendLine($"{t.Name}: {t.State}");
        }

        sb.AppendLine($"Plataforma: {Session.Platform}; aparelho: {(Session.DeviceId is null ? "nenhum" : "escolhido")}");
        sb.AppendLine($"Desempenho: {Settings.PerfPreference}; animações: {(Settings.ReduceMotion ? "reduzidas" : "do Windows")}; aparência: {Settings.Theme}");
        return LogMasker.Mask(sb.ToString());
    }

    private static string ReasonText(string reason) => reason switch
    {
        "manual" => "escolhido por você",
        "sinais_normais" => "máquina folgada",
        "recuperando" => "voltando ao normal",
        "low_power" => "economia de energia",
        "memory_warning" or "memory_critical" => "pouca memória",
        "hardware_modesto" => "máquina modesta",
        _ when reason.StartsWith("thermal", StringComparison.Ordinal) => "máquina quente",
        _ => reason,
    };

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EngineSession.Status))
        {
            OnPropertyChanged(nameof(EngineText));
            if (Session.IsReady)
            {
                _ = RefreshAsync();
            }
        }
    }
}

/// <summary>O que o app sabe de si e da máquina (o app WinUI preenche; os testes inventam).</summary>
public sealed record AppEnvironmentInfo
{
    public string AppVersion { get; init; } = "0.0.0";
    public string OsDescription { get; init; } = System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    public string? PythonPath { get; init; }
    public string DocumentsFolder { get; init; } = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "Mo baile");
    public string AppLogFolder { get; init; } = string.Empty;
    public string SettingsPath { get; init; } = JsonFileSettingsStore.DefaultPath;

    public string ReportsFolder => System.IO.Path.Combine(DocumentsFolder, "Relatos");
}
