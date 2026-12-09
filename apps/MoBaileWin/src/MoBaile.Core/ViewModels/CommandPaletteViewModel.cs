using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MoBaile.Core.ViewModels;

/// <summary>Um comando da paleta: ir para uma tela ou uma ação dela.</summary>
public sealed record PaletteCommand
{
    public required string Id { get; init; }
    public required string Title { get; init; }

    /// <summary>"Ir para", "Execução", "Rede HTTP"… (a seção do comando).</summary>
    public string Group { get; init; } = string.Empty;

    /// <summary>Outros nomes que acham o comando ("captura", "proxy", "har"…).</summary>
    public string Keywords { get; init; } = string.Empty;

    /// <summary>Atalho para mostrar ("Ctrl+1", "F5").</summary>
    public string Shortcut { get; init; } = string.Empty;

    /// <summary>Segoe Fluent Icons.</summary>
    public string Glyph { get; init; } = "";

    public Func<bool> IsAvailable { get; init; } = () => true;

    public required Func<Task> Execute { get; init; }
}

/// <summary>Um resultado da busca, com a pontuação e o motivo de estar desligado.</summary>
public sealed record PaletteResult(PaletteCommand Command, int Score, bool Recent, bool Available)
{
    public string Title => Command.Title;

    public string Group => Recent ? $"Recente · {Command.Group}" : Command.Group;

    public string Shortcut => Command.Shortcut;

    public bool HasShortcut => Command.Shortcut.Length > 0;

    public string Glyph => Command.Glyph;

    public double Opacity => Available ? 1.0 : 0.45;

    public string AccessibleName =>
        $"{Command.Title}, {Command.Group}{(Command.Shortcut.Length > 0 ? $", atalho {Command.Shortcut}" : string.Empty)}{(Available ? string.Empty : ", indisponível agora")}";
}

/// <summary>Busca aproximada: letras em ordem, sem acento nem caixa; começo de palavra e sequência valem mais.</summary>
public static class FuzzyMatcher
{
    /// <summary>Pontuação (maior é melhor) ou nulo quando as letras não aparecem em ordem.</summary>
    public static int? Score(string query, string text)
    {
        var q = Fold(query).Replace(" ", string.Empty, StringComparison.Ordinal);
        if (q.Length == 0)
        {
            return 0;
        }

        var t = Fold(text);
        var direto = t.IndexOf(q, StringComparison.Ordinal);
        if (direto >= 0)
        {
            // Trecho inteiro: muito melhor, e mais ainda no começo de uma palavra.
            return 1000 - direto + (direto == 0 || t[direto - 1] == ' ' ? 200 : 0) - t.Length;
        }

        int score = 0, ti = 0, seguidas = 0;
        foreach (var c in q)
        {
            var achou = false;
            while (ti < t.Length)
            {
                var atual = t[ti];
                var inicio = ti == 0 || t[ti - 1] == ' ';
                ti++;
                if (atual == c)
                {
                    seguidas++;
                    score += 10 + (inicio ? 25 : 0) + (seguidas > 1 ? 15 : 0);
                    achou = true;
                    break;
                }

                seguidas = 0;
                score -= 1;
            }

            if (!achou)
            {
                return null;
            }
        }

        return score - t.Length / 4;
    }

    public static string Fold(string s)
    {
        var d = (s ?? string.Empty).Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Paleta de comandos (Ctrl+K ou Ctrl+Shift+P, como o Mac): busca aproximada
/// nas telas e nas ações principais de cada uma; os recentes vêm primeiro com a
/// busca vazia. Teclado: ↑/↓ escolhem, Enter roda, Esc fecha.
/// </summary>
public sealed class CommandPaletteViewModel : ObservableObject
{
    public const int MaxResults = 40;

    private readonly IReadOnlyList<PaletteCommand> _commands;
    private readonly AppSettings? _settings;
    private string _query = string.Empty;
    private int _selectedIndex = -1;

    public CommandPaletteViewModel(IEnumerable<PaletteCommand> commands, AppSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(commands);
        _commands = commands.ToList();
        _settings = settings;
        Refresh();
    }

    public ObservableCollection<PaletteResult> Results { get; } = [];

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set => SetProperty(ref _selectedIndex, Results.Count == 0 ? -1 : Math.Clamp(value, 0, Results.Count - 1));
    }

    public PaletteResult? Selected => _selectedIndex >= 0 && _selectedIndex < Results.Count ? Results[_selectedIndex] : null;

    public bool IsEmpty => Results.Count == 0;

    public string StatusText => Results.Count switch
    {
        0 => "Nenhum comando com esse nome.",
        1 => "1 comando",
        _ => $"{Results.Count} comandos",
    };

    /// <summary>↑/↓ com volta no fim e no começo.</summary>
    public void Move(int delta)
    {
        if (Results.Count == 0)
        {
            return;
        }

        var i = ((_selectedIndex < 0 ? (delta > 0 ? -1 : 0) : _selectedIndex) + delta) % Results.Count;
        SelectedIndex = i < 0 ? i + Results.Count : i;
        OnPropertyChanged(nameof(Selected));
    }

    /// <summary>Roda o escolhido. Devolve se rodou (comando indisponível não roda).</summary>
    public async Task<bool> ExecuteSelectedAsync() => Selected is { } r && await ExecuteAsync(r).ConfigureAwait(true);

    public async Task<bool> ExecuteAsync(PaletteResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.Command.IsAvailable())
        {
            return false;
        }

        _settings?.RememberCommand(result.Command.Id);
        await result.Command.Execute().ConfigureAwait(true);
        return true;
    }

    public void Refresh()
    {
        var recentes = _settings?.RecentCommands ?? [];
        IEnumerable<PaletteResult> lista;
        if (_query.Trim().Length == 0)
        {
            var porId = _commands.ToDictionary(c => c.Id);
            var primeiro = recentes.Where(porId.ContainsKey).Select(id => porId[id]).ToList();
            lista = primeiro.Select(c => new PaletteResult(c, 0, true, c.IsAvailable()))
                .Concat(_commands.Except(primeiro).Select(c => new PaletteResult(c, 0, false, c.IsAvailable())));
        }
        else
        {
            lista = _commands
                .Select(c =>
                {
                    var titulo = FuzzyMatcher.Score(_query, c.Title);
                    var extra = FuzzyMatcher.Score(_query, $"{c.Group} {c.Keywords}");
                    int? score = titulo is { } a ? (extra is { } b ? Math.Max(a, b - 50) : a) : extra - 50;
                    if (score is { } s && recentes.Contains(c.Id))
                    {
                        score = s + 30;
                    }

                    return (c, score);
                })
                .Where(x => x.score is not null)
                .Select(x => new PaletteResult(x.c, x.score!.Value, recentes.Contains(x.c.Id), x.c.IsAvailable()))
                .OrderByDescending(r => r.Available)
                .ThenByDescending(r => r.Score)
                .ThenBy(r => r.Title, StringComparer.CurrentCulture);
        }

        Results.Clear();
        foreach (var r in lista.Take(MaxResults))
        {
            Results.Add(r);
        }

        _selectedIndex = Results.Count == 0 ? -1 : Math.Max(0, Results.ToList().FindIndex(r => r.Available));
        OnPropertyChanged(nameof(SelectedIndex));
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(StatusText));
    }
}
