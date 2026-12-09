using System.Text.Json;

namespace MoBaile.Core.Dto;

// Aba Execução (project.*, run.*): os mesmos campos do EngineDTO+Execution.swift.

/// <summary>Um projeto de automação do dono, do registro do motor.</summary>
public sealed record ExecProject
{
    public string Id { get; init; } = string.Empty;
    public string Root { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Entry { get; init; }
    public bool Trusted { get; init; }
    public double? OpenedAt { get; init; }
    public string? InterpreterOverride { get; init; }
    public string? EntryOverride { get; init; }
}

public sealed record ExecProjectResult
{
    public ExecProject? Project { get; init; }
}

public sealed record ExecProjectList
{
    public IReadOnlyList<ExecProject> Projects { get; init; } = [];
}

public sealed record ExecForgotten
{
    public bool Removed { get; init; }
}

public sealed record ExecEntry
{
    public string? File { get; init; }
    public string? Function { get; init; }
    public bool Found { get; init; }
}

public sealed record ExecCandidate
{
    public string Path { get; init; } = string.Empty;
    public string? Version { get; init; }
    public string? Behave { get; init; }
}

public sealed record ExecInterpreter
{
    public string? Path { get; init; }

    /// <summary><c>manual</c>, <c>run_configuration</c>, <c>pycharm_sdk</c>, <c>venv</c> ou nulo.</summary>
    public string? Source { get; init; }
    public bool Exists { get; init; }
    public IReadOnlyList<ExecCandidate> Candidates { get; init; } = [];

    public bool Usable => Path is not null && Exists;

    public bool IsManual => Source == "manual";
}

public sealed record ExecRunConfiguration
{
    public string? Name { get; init; }
    public string? File { get; init; }
    public IReadOnlyList<string> EnvNames { get; init; } = [];
}

public sealed record ExecConfig
{
    public string Name { get; init; } = string.Empty;
    public bool Active { get; init; }
    public bool Found { get; init; }
    public string? File { get; init; }
    public int? Line { get; init; }
    public string? Platform { get; init; }

    /// <summary>Valores permitidos da config (texto, número ou booleano, como estão no arquivo).</summary>
    public IReadOnlyDictionary<string, JsonElement> Values { get; init; } = new Dictionary<string, JsonElement>();
    public string? Hub { get; init; }
    public bool Cloud { get; init; }
    public string? HubState { get; init; }
    public IReadOnlyList<string> Keys { get; init; } = [];
}

public sealed record ExecSuiteRun
{
    public string? Squad { get; init; }
    public string? Feature { get; init; }
    public int? Line { get; init; }
    public bool Found { get; init; }
    public string? Path { get; init; }
    public string? Title { get; init; }
    public IReadOnlyList<string> Scenarios { get; init; } = [];
}

public sealed record ExecSuite
{
    public string Name { get; init; } = string.Empty;
    public bool Defined { get; init; }
    public int? Line { get; init; }
    public IReadOnlyList<ExecSuiteRun> Runs { get; init; } = [];
}

public sealed record ExecProblem
{
    public string? File { get; init; }
    public int? Line { get; init; }
    public string Message { get; init; } = string.Empty;
}

/// <summary><c>project.inspect</c> e <c>project.configure</c>: o <c>main</c> resumido, sem executar nada.</summary>
public sealed record ExecInspection
{
    public ExecProject Project { get; init; } = new();
    public ExecEntry Entry { get; init; } = new();
    public ExecInterpreter Interpreter { get; init; } = new();
    public string? WorkingDir { get; init; }
    public ExecRunConfiguration? RunConfiguration { get; init; }
    public string? ActiveConfig { get; init; }
    public string? HubState { get; init; }
    public string? HubReason { get; init; }
    public IReadOnlyList<ExecConfig> Configs { get; init; } = [];
    public IReadOnlyList<ExecSuite> Suites { get; init; } = [];
    public IReadOnlyList<string> UnusedSuites { get; init; } = [];
    public IReadOnlyList<ExecProblem> Problems { get; init; } = [];

    /// <summary>A config do <c>init(...)</c> ativo, quando o motor achou a definição.</summary>
    public ExecConfig? ActiveConfiguration =>
        Configs.FirstOrDefault(c => c.Active) ?? (ActiveConfig is { } nome ? Configs.FirstOrDefault(c => c.Name == nome) : null);

    /// <summary>
    /// Onde a execução roda: <c>cloud</c> ganha de tudo; sem <c>hub_state</c>
    /// (motor antigo), local; valor desconhecido vira <c>unknown</c> (falha fechado).
    /// </summary>
    public string RunHub
    {
        get
        {
            if (ActiveConfiguration?.Cloud == true)
            {
                return "cloud";
            }

            var estado = HubState ?? ActiveConfiguration?.HubState;
            return estado switch
            {
                null => "local",
                "local" or "cloud" or "unknown" => estado,
                _ => "unknown",
            };
        }
    }
}

public sealed record ExecDoctorCheck
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;

    /// <summary><c>ok</c>, <c>warn</c>, <c>fail</c> ou <c>skip</c>.</summary>
    public string State { get; init; } = "skip";
    public string Message { get; init; } = string.Empty;
    public string? Hint { get; init; }
    public bool NeedsTrust { get; init; }
}

public sealed record ExecDoctorSummary
{
    public int Ok { get; init; }
    public int Warn { get; init; }
    public int Fail { get; init; }
    public int Skip { get; init; }
}

/// <summary><c>project.doctor</c>: pré-requisitos, uma linha por checagem.</summary>
public sealed record ExecDoctor
{
    public string? ProjectId { get; init; }
    public IReadOnlyList<ExecDoctorCheck> Checks { get; init; } = [];
    public ExecDoctorSummary Summary { get; init; } = new();
    public bool Ready { get; init; }
    public bool Trusted { get; init; }

    public bool NeedsTrust => Checks.Any(c => c.NeedsTrust);
}

public sealed record ExecRunCommand
{
    public string? Interpreter { get; init; }
    public string? Entry { get; init; }
    public string? WorkingDir { get; init; }
}

public sealed record ExecRunVideo
{
    /// <summary><c>scrcpy</c>, <c>screenrecord</c>, <c>simctl</c> ou nulo (sem vídeo).</summary>
    public string? Mode { get; init; }
    public string? Warning { get; init; }
}

/// <summary><c>run.start</c>.</summary>
public sealed record ExecRunStarted
{
    public string RunId { get; init; } = string.Empty;
    public string? ProjectId { get; init; }
    public string? Folder { get; init; }
    public string? DeviceId { get; init; }
    public string? Platform { get; init; }
    public string? Config { get; init; }
    public ExecRunCommand? Command { get; init; }
    public ExecRunVideo? Video { get; init; }
    public double? StartedAt { get; init; }
}

/// <summary><c>run.stop</c>.</summary>
public sealed record ExecRunStopped
{
    public bool Running { get; init; }
    public bool Stopped { get; init; }
    public string? RunId { get; init; }
}

public sealed record ExecActiveRun
{
    public string RunId { get; init; } = string.Empty;
    public string? ProjectId { get; init; }
    public string? ProjectName { get; init; }
    public string? DeviceId { get; init; }
    public string? Platform { get; init; }
    public string? Folder { get; init; }
    public double? StartedAt { get; init; }
    public double? ElapsedS { get; init; }
    public int? Lines { get; init; }

    /// <summary>Modo do vídeo (texto) ou nulo; lido como JSON para tolerar formato novo.</summary>
    public JsonElement Video { get; init; }
    public bool Stopping { get; init; }
}

public sealed record ExecRunCountSet
{
    public int Passed { get; init; }
    public int Failed { get; init; }
    public int Skipped { get; init; }
    public int Undefined { get; init; }
    public int Errors { get; init; }
    public int Untested { get; init; }
}

public sealed record ExecRunCounts
{
    public ExecRunCountSet Features { get; init; } = new();
    public ExecRunCountSet Scenarios { get; init; } = new();
    public ExecRunCountSet Steps { get; init; } = new();
    public int Summaries { get; init; }
}

/// <summary><c>run.finished</c> (e o <c>last</c> do <c>run.status</c>).</summary>
public sealed record ExecRunFinished
{
    public string? RunId { get; init; }

    /// <summary><c>passed</c>, <c>failed</c>, <c>indeterminate</c> ou <c>cancelled</c>.</summary>
    public string Status { get; init; } = "indeterminate";
    public ExecRunCounts? Counts { get; init; }
    public int? ExitCode { get; init; }
    public string? Folder { get; init; }
    public string? Video { get; init; }
    public string? VideoWarning { get; init; }
    public string? Message { get; init; }
    public double? DurationS { get; init; }
}

/// <summary><c>run.status</c>.</summary>
public sealed record ExecRunStatus
{
    public bool Running { get; init; }
    public ExecActiveRun? Run { get; init; }
    public ExecRunFinished? Last { get; init; }
}

/// <summary><c>run.log</c>: uma linha do console, já mascarada pelo motor.</summary>
public sealed record ExecRunLog
{
    public string? RunId { get; init; }
    public string Line { get; init; } = string.Empty;
}
