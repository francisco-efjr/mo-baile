using System.Globalization;
using System.Text.RegularExpressions;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Cor de uma linha do console: falha, resumo aprovado, detalhe apagado ou normal.</summary>
public enum ConsoleTone
{
    Normal,
    Fail,
    Pass,
    Dim,
}

/// <summary>Uma linha do console da execução.</summary>
public sealed record ConsoleLine(string Text, ConsoleTone Tone);

/// <summary>Um interpretador desta máquina que o dono pode escolher.</summary>
public sealed record CandidateRow(ExecCandidate Candidate)
{
    public string Path => Candidate.Path;

    public string Detail => string.Join(" · ", new[]
    {
        Candidate.Version is { } v ? $"Python {v}" : null,
        Candidate.Behave is { } b ? $"behave {b}" : "sem behave",
    }.Where(s => s is not null));

    public bool HasBehave => Candidate.Behave is not null;
}

/// <summary>Uma config do <c>init(...)</c>, como a coluna Projeto do Mac mostra.</summary>
public sealed record ConfigRow(ExecConfig Config)
{
    private static readonly string[] Order = ["platformName", "automationName", "udid", "deviceName", "platformVersion", "appPackage", "appActivity", "bundleId", "app"];

    public string Name => Config.Name;

    public string State => Config.Active ? "ativa" : "comentada";

    public string Platform => ExecutionText.Platform(Config.Platform) ?? string.Empty;

    public string HubKind => Config.Cloud ? "cloud" : Config.HubState ?? "local";

    public string HubLabel => ExecutionText.HubLabel(HubKind) + (Config.Hub is { } h ? $" · {h}" : string.Empty);

    public string Location => Config.File is { } f ? (Config.Line is { } l ? $"{f}:{l}" : f) : (Config.Found ? string.Empty : "definição não encontrada");

    public string Values => string.Join("\n", Config.Values
        .OrderBy(v => Array.IndexOf(Order, v.Key) is var i and >= 0 ? i : int.MaxValue)
        .ThenBy(v => v.Key, StringComparer.Ordinal)
        .Select(v => $"{v.Key}: {EngineJson.Display(v.Value)}"));

    public string AccessibleName => $"Config {Name}, {State}, {Platform}, hub {HubLabel}";
}

/// <summary>Uma suíte chamada pelo <c>main</c> e as features que ela roda.</summary>
public sealed record SuiteRow(int Number, ExecSuite Suite)
{
    public string Title => $"{Number}. {Suite.Name}{(Suite.Defined ? string.Empty : " (não definida)")}";

    public string Runs => Suite.Runs.Count == 0
        ? "nenhum executar(squad, feature)"
        : string.Join("\n", Suite.Runs.Select(r => r.Found
            ? $"• {r.Squad}/{r.Feature}{(r.Title is { } t ? $" · {t}" : string.Empty)} · {Cenarios(r.Scenarios.Count)}"
            : $"• Não achei {r.Feature ?? "a feature"} (procurei em features/, {r.Squad ?? "<squad>"}/, {r.Squad ?? "<squad>"}/features/ e na raiz)"));

    private static string Cenarios(int n) => n == 1 ? "1 cenário" : $"{n} cenários";
}

/// <summary>Uma checagem do doctor, já em texto.</summary>
public sealed record DoctorRow(ExecDoctorCheck Check)
{
    public string Label => Check.Label;

    public string State => Check.State;

    public string StateWord => ExecutionText.DoctorWord(Check.State);

    public string Message => Check.Message;

    public string Hint => Check.Hint ?? string.Empty;

    public bool HasHint => !string.IsNullOrEmpty(Check.Hint);

    public string AccessibleName => $"{Check.Label}: {StateWord}. {Check.Message}{(HasHint ? $" {Check.Hint}" : string.Empty)}";
}

/// <summary>O banner do <c>run.finished</c>: título, contagens e duração, já em texto.</summary>
public sealed record ExecResultSummary(ExecRunFinished Result)
{
    public string Kind => Result.Status switch
    {
        "passed" or "failed" or "cancelled" => Result.Status,
        _ => "indeterminate",
    };

    public string Title => Kind switch
    {
        "passed" => "Passou",
        "failed" => "Falhou",
        "cancelled" => "Cancelado",
        _ => "Indeterminado",
    };

    public IReadOnlyList<string> Counts => Result.Counts is { } c
        ? [ExecutionText.CountsText("Features", c.Features, feminine: true), ExecutionText.CountsText("Cenários", c.Scenarios, feminine: false), ExecutionText.CountsText("Steps", c.Steps, feminine: false)]
        : [];

    public string CountsText => string.Join("\n", Counts);

    public string Duration => Result.DurationS is { } s ? ExecutionText.Duration(s) : string.Empty;

    public string Message => Result.Message?.Trim() ?? string.Empty;

    public string Headline => string.Join(" · ", new[] { Title, Duration }.Where(s => s.Length > 0));

    public bool HasFolder => !string.IsNullOrEmpty(Result.Folder);

    public bool HasVideo => !string.IsNullOrEmpty(Result.Video);

    public string VideoWarning => Result.VideoWarning ?? string.Empty;
}

/// <summary>Textos e regras puras da aba Execução (as do <c>ExecutionModels.swift</c>).</summary>
public static partial class ExecutionText
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string InterpreterSource(string? source) => source switch
    {
        "manual" => "escolhido por você",
        "run_configuration" => "run configuration do PyCharm",
        "pycharm_sdk" => "SDK do PyCharm",
        "venv" => "venv do projeto",
        _ => "não encontrado",
    };

    public static string? Platform(string? id) => id switch
    {
        "android" => "Android",
        "ios" => "iOS",
        _ => null,
    };

    public static string HubLabel(string hub) => hub switch
    {
        "local" => "Local",
        "cloud" => "Nuvem (bloqueada)",
        _ => "Não confirmado",
    };

    public static string DoctorWord(string state) => state switch
    {
        "ok" => "ok",
        "warn" => "atenção",
        "fail" => "falha",
        _ => "pulada",
    };

    /// <summary>"6 ok · 1 atenção · 1 falha · 3 puladas", sem os zeros.</summary>
    public static string DoctorSummary(ExecDoctorSummary s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var partes = new List<string>();
        if (s.Ok > 0)
        {
            partes.Add($"{s.Ok} ok");
        }

        if (s.Warn > 0)
        {
            partes.Add($"{s.Warn} atenção");
        }

        if (s.Fail > 0)
        {
            partes.Add(s.Fail == 1 ? "1 falha" : $"{s.Fail} falhas");
        }

        if (s.Skip > 0)
        {
            partes.Add(s.Skip == 1 ? "1 pulada" : $"{s.Skip} puladas");
        }

        return string.Join(" · ", partes);
    }

    /// <summary>Por que o Rodar está bloqueado, ou nulo quando pode rodar.</summary>
    public static string? RunBlockReason(ExecInspection? inspection, bool engineReady, bool busy)
    {
        if (!engineReady)
        {
            return "O motor não está no ar.";
        }

        if (inspection is null)
        {
            return busy ? "Lendo o projeto…" : "Abra um projeto para rodar.";
        }

        if (!inspection.Entry.Found || inspection.Entry.File is null)
        {
            return "Não achei o arquivo de entrada do projeto (main.py, run.py ou __main__.py).";
        }

        if (!inspection.Interpreter.Usable)
        {
            return inspection.Interpreter.Path is { } caminho
                ? $"O interpretador {caminho} não existe nesta máquina. Escolha outro em Interpretador."
                : "Nenhum interpretador encontrado. Escolha um em Interpretador.";
        }

        if (inspection.ActiveConfig is not { } ativa)
        {
            return "O main não tem um init(...) ativo: descomente uma config para rodar.";
        }

        if (inspection.RunHub == "cloud")
        {
            var host = inspection.ActiveConfiguration?.Hub is { } h ? $" ({h})" : string.Empty;
            return $"A config ativa {ativa} roda na nuvem{host}. Nesta versão só roda local: troque o init no main.";
        }

        return null;
    }

    /// <summary>"Cenários: 1 passou, 1 falhou". O que passou sempre aparece; o resto, só quando não é zero.</summary>
    public static string CountsText(string label, ExecRunCountSet c, bool feminine)
    {
        ArgumentNullException.ThrowIfNull(c);
        var partes = new List<string> { c.Passed == 1 ? "1 passou" : $"{c.Passed} passaram" };
        if (c.Failed > 0)
        {
            partes.Add(c.Failed == 1 ? "1 falhou" : $"{c.Failed} falharam");
        }

        if (c.Errors > 0)
        {
            partes.Add($"{c.Errors} com erro");
        }

        if (c.Undefined > 0)
        {
            partes.Add($"{c.Undefined} {Gender(c.Undefined, feminine, "indefinid")}");
        }

        if (c.Skipped > 0)
        {
            partes.Add($"{c.Skipped} {Gender(c.Skipped, feminine, "pulad")}");
        }

        if (c.Untested > 0)
        {
            partes.Add($"{c.Untested} não {Gender(c.Untested, feminine, "testad")}");
        }

        return $"{label}: {string.Join(", ", partes)}";
    }

    private static string Gender(int n, bool feminine, string stem) => stem + (feminine ? "a" : "o") + (n == 1 ? string.Empty : "s");

    /// <summary>"1,2 s" abaixo de um minuto; "2 min 05 s" acima; "1 h 02 min" acima de uma hora.</summary>
    public static string Duration(double seconds)
    {
        var s = Math.Max(0, seconds);
        if (s < 60)
        {
            return string.Create(PtBr, $"{s:0.0} s");
        }

        var total = (int)Math.Round(s, MidpointRounding.AwayFromZero);
        return total < 3600
            ? string.Create(PtBr, $"{total / 60} min {total % 60:00} s")
            : string.Create(PtBr, $"{total / 3600} h {total % 3600 / 60:00} min");
    }

    /// <summary>Tempo decorrido da execução em andamento: "00:42", "1:02:03".</summary>
    public static string Elapsed(double seconds)
    {
        var total = Math.Max(0, (int)seconds);
        int h = total / 3600, m = total % 3600 / 60, s = total % 60;
        return h > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{h}:{m:00}:{s:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{m:00}:{s:00}");
    }

    /// <summary>Cor da linha no console: resumo do behave, falha e traceback.</summary>
    public static ConsoleTone Tone(string line)
    {
        var l = (line ?? string.Empty).ToLowerInvariant();
        if (l.Contains("traceback", StringComparison.Ordinal) || l.Contains("error", StringComparison.Ordinal)
            || l.Contains("erro", StringComparison.Ordinal) || FailRegex().IsMatch(l))
        {
            return ConsoleTone.Fail;
        }

        if (PassRegex().IsMatch(l))
        {
            return ConsoleTone.Pass;
        }

        return l.StartsWith("  ", StringComparison.Ordinal) && (l.Contains("# ", StringComparison.Ordinal) || l.EndsWith("...", StringComparison.Ordinal))
            ? ConsoleTone.Dim
            : ConsoleTone.Normal;
    }

    [GeneratedRegex(@"\b[1-9]\d* (failed|error)")]
    private static partial Regex FailRegex();

    [GeneratedRegex(@"\d+ (features?|scenarios?|steps?) passed")]
    private static partial Regex PassRegex();
}
