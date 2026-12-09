using System.Globalization;
using MoBaile.Core.Dto;

namespace MoBaile.Core.ViewModels;

/// <summary>Textos da tela Início, iguais aos do Mac (<c>HomeCopy</c>).</summary>
public static class HomeText
{
    /// <summary>"Aparelho Android pelo cabo · conectado · tudo pronto".</summary>
    public static string TargetDetail(HomeTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var ios = string.Equals(target.Platform, "ios", StringComparison.OrdinalIgnoreCase);
        var kind = target.Kind.ToLowerInvariant() switch
        {
            "simulator" => "Simulador iOS",
            "emulator" => "Emulador Android",
            _ => ios ? "iPhone pelo cabo" : "Aparelho Android pelo cabo",
        };
        var parts = new List<string> { kind, target.Connected ? "conectado" : target.Running ? "ligado" : "desligado" };
        if (target.Capabilities.Tap && target.BlockedBy.Count == 0)
        {
            parts.Add("tudo pronto");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Liga o que está desligado, usa o que já está ligado.</summary>
    public static string TargetAction(HomeTarget target, bool booting)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Running)
        {
            return "Usar este aparelho";
        }

        return booting ? "Iniciando…" : "Iniciar emulador";
    }

    /// <summary>"agora há pouco", "há 3 h", "ontem", "há 5 dias".</summary>
    public static string RelativeDate(double epochSeconds, DateTimeOffset now)
    {
        var then = DateTimeOffset.FromUnixTimeMilliseconds((long)(epochSeconds * 1000));
        var diff = now - then;
        if (diff.TotalMinutes < 1)
        {
            return "agora há pouco";
        }

        if (diff.TotalHours < 1)
        {
            return $"há {(int)diff.TotalMinutes} min";
        }

        if (diff.TotalDays < 1)
        {
            return $"há {(int)diff.TotalHours} h";
        }

        return (int)diff.TotalDays == 1 ? "ontem" : $"há {(int)diff.TotalDays} dias";
    }

    /// <summary>Tipo do recente em palavras.</summary>
    public static string RecentKind(string kind) => kind switch
    {
        "report" => "Relatório",
        "flow" => "Fluxo",
        "maestro" => "Flow do Maestro",
        "page_object" => "Page Object",
        _ => kind,
    };

    /// <summary>Tela do app que reabre o recente; nulo abre no Explorer.</summary>
    public static string? RecentPage(string kind) => kind switch
    {
        "report" => "report",
        "page_object" => "workspace",
        "flow" or "maestro" => "flows",
        _ => null,
    };

    /// <summary>"Pixel 10 · emulador Android", para o cartão do aparelho em uso.</summary>
    public static string? CurrentDevice(string? deviceId, string? platform, IEnumerable<HomeTarget> targets)
    {
        if (deviceId is null)
        {
            return null;
        }

        var target = targets.FirstOrDefault(t => t.Id == deviceId);
        var ios = string.Equals(platform, "ios", StringComparison.OrdinalIgnoreCase);
        var kind = target is null
            ? ios ? "iPhone" : "Android"
            : target.Kind == "emulator" ? "emulador Android" : ios ? "iPhone pelo cabo" : "Android pelo cabo";
        return string.Create(CultureInfo.InvariantCulture, $"{target?.Name ?? deviceId} · {kind}");
    }
}
