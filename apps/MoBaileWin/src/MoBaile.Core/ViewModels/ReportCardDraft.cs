using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using MoBaile.Core.Dto;

namespace MoBaile.Core.ViewModels;

/// <summary>Uma regra de valor da spec, para o menu Inserir regra e a ajuda (RE-08).</summary>
public sealed record ValueRule(string Title, string Token, string Example, string Checks, Func<string, string> Apply);

/// <summary>
/// As regras de valor da spec (<c>engine/.../report/rules.py</c>), iguais às do Mac
/// (<c>ReportValueRules.swift</c>). A conferência de verdade é do motor; aqui é só o
/// que ajuda a digitar e o aviso de regra que não existe.
/// </summary>
public static partial class ReportValueRules
{
    /// <summary>Regras que valem para o valor inteiro, sem <c>|</c>.</summary>
    public static IReadOnlyList<string> WholeValueTokens { get; } = ["preenchido", "numero", "data", "soma_itens"];

    public static IReadOnlyList<ValueRule> Rules { get; } =
    [
        new("Qualquer valor", "[preenchido]", "[preenchido]", "o valor existe e não está vazio", _ => "[preenchido]"),
        new("Número", "[numero]", "[numero]", "um número, como 12 ou 30.5", _ => "[numero]"),
        new("Data dd/mm/aaaa", "[data]", "[data]", "uma data, como 19/11/2026", _ => "[data]"),
        new("Um dos valores", "[a|b]", "[avulso|empresa]", "um dos valores entre colchetes; vale também no meio do texto",
            v => v.Length == 0 ? "[opção1|opção2]" : $"[{v}|opção2]"),
        new("Expressão regular", "re:", "re:^[A-Z]{3}$", "a expressão regular inteira (ex.: moeda ISO 4217)",
            v => v.StartsWith("re:", StringComparison.Ordinal) ? v : "re:" + v),
        new("Chave do fluxo", "{fluxo}", "app:{fluxo}:home", "troca pelo nome de cada fluxo da spec", v => v + "{fluxo}"),
        new("Soma de price × quantity", "[soma_itens]", "[soma_itens]", "no value: a soma de price × quantity dos itens, sem frete nem imposto",
            _ => "[soma_itens]"),
    ];

    public const string KeyAlternativeHelp = "Chave a|b: basta uma das chaves atender (ex.: item_id|item_name).";

    public const string FooterHelp = "Qualquer outro texto é comparado igual, sem espaços nas pontas. Em items, todos os itens do evento são conferidos: um objeto na lista vale para todos.";

    [GeneratedRegex(@"\[([A-Za-z_]+)\]")]
    private static partial Regex TokenRegex();

    /// <summary>A primeira regra <c>[palavra]</c> que não existe, com a sugestão mais parecida. <c>re:</c> fica de fora.</summary>
    public static (string Token, string? Suggestion)? UnknownToken(string value)
    {
        if (string.IsNullOrEmpty(value) || value.StartsWith("re:", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (Match m in TokenRegex().Matches(value))
        {
            var word = m.Groups[1].Value;
            if (WholeValueTokens.Contains(word))
            {
                continue;
            }

            var suggestion = WholeValueTokens
                .Select(t => (Token: t, Distance: Distance(word.ToLowerInvariant(), t)))
                .Where(t => t.Distance <= 2)
                .OrderBy(t => t.Distance)
                .Select(t => $"[{t.Token}]")
                .FirstOrDefault();
            return ($"[{word}]", suggestion);
        }

        return null;
    }

    /// <summary>Distância de edição (Levenshtein).</summary>
    public static int Distance(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            previous = current;
        }

        return previous[b.Length];
    }
}

/// <summary>Um par chave e valor no formulário. Lista, objeto ou número do JSON vira texto JSON (<see cref="IsJson"/>).</summary>
public sealed class FieldDraft : ObservableObject
{
    private string _key;
    private string _value;
    private bool _isJson;
    private string? _keyIssue;
    private string? _valueIssue;
    private bool _valueBlocking;

    public FieldDraft(string key = "", string value = "", bool isJson = false)
    {
        _key = key;
        _value = value;
        _isJson = isJson;
    }

    public static FieldDraft From(SpecPair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        return pair.Value.ValueKind == JsonValueKind.String
            ? new FieldDraft(pair.Key, pair.Value.GetString() ?? string.Empty)
            : new FieldDraft(pair.Key, pair.Value.ValueKind == JsonValueKind.Undefined ? string.Empty : pair.Value.GetRawText(), isJson: true);
    }

    public string Key
    {
        get => _key;
        set => SetProperty(ref _key, value ?? string.Empty);
    }

    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value ?? string.Empty);
    }

    /// <summary>O valor vai como JSON (lista de <c>items</c>, número), e não como texto.</summary>
    public bool IsJson
    {
        get => _isJson;
        set => SetProperty(ref _isJson, value);
    }

    /// <summary>Problema da chave (sem nome, repetida). Sempre impede salvar.</summary>
    public string? KeyIssue
    {
        get => _keyIssue;
        internal set
        {
            if (SetProperty(ref _keyIssue, value))
            {
                OnPropertyChanged(nameof(HasKeyIssue));
            }
        }
    }

    /// <summary>Problema do valor: JSON quebrado (impede) ou regra que não existe (só avisa).</summary>
    public string? ValueIssue
    {
        get => _valueIssue;
        internal set
        {
            if (SetProperty(ref _valueIssue, value))
            {
                OnPropertyChanged(nameof(HasValueIssue));
            }
        }
    }

    public bool ValueBlocking
    {
        get => _valueBlocking;
        internal set => SetProperty(ref _valueBlocking, value);
    }

    public bool HasKeyIssue => KeyIssue is not null;

    public bool HasValueIssue => ValueIssue is not null;

    /// <summary>Linha sem chave e sem valor: sai ao gravar e não conta como problema.</summary>
    public bool IsBlank => Key.Trim().Length == 0 && Value.Trim().Length == 0;

    /// <summary>Nome para o Narrador: <c>item_id|item_name</c> vira "item_id ou item_name".</summary>
    public string SpokenKey => Key.Trim().Length == 0 ? "parâmetro sem nome" : Key.Trim().Replace("|", " ou ", StringComparison.Ordinal);

    internal string Signature => $"{Key}\u0001{Value}\u0001{IsJson}";
}

/// <summary>Uma variação: os parâmetros que mudam nela.</summary>
public sealed class VariationDraft
{
    public ObservableCollection<FieldDraft> Fields { get; } = [];
}

/// <summary>
/// Card da spec no formulário (<c>report.card</c> / <c>report.cards</c>). Os valores viram
/// texto; o que era lista, objeto ou número volta como JSON, e JSON inválido é recusado
/// antes de ir ao motor. <see cref="Validate"/> diz o problema campo a campo.
/// </summary>
public sealed class CardDraft : ObservableObject
{
    private string _secao;
    private string _titulo;
    private string _evento;
    private string _obs;
    private string? _eventoIssue;
    private IReadOnlyList<string> _problems = [];
    private bool _suspend;

    public CardDraft(ReportCardPayload card)
    {
        ArgumentNullException.ThrowIfNull(card);
        CardIndex = card.CardIndex;
        TotalCards = card.Cards;
        PrintName = card.Print;
        ObsPerFlow = card.ObsPorFluxo;
        ParamsPerFlow = card.ParamsPorFluxo;
        _secao = card.Secao ?? string.Empty;
        _titulo = card.Titulo ?? string.Empty;
        _evento = card.Evento ?? string.Empty;
        _obs = card.Obs ?? string.Empty;
        _suspend = true;
        foreach (var p in card.Params)
        {
            AddField(Params, FieldDraft.From(p));
        }

        foreach (var v in card.Variacoes)
        {
            var variation = new VariationDraft();
            foreach (var p in v)
            {
                AddField(variation.Fields, FieldDraft.From(p));
            }

            AddVariation(variation);
        }

        _suspend = false;
        Params.CollectionChanged += Collection_Changed;
        Variacoes.CollectionChanged += Collection_Changed;
        Validate();
    }

    /// <summary>Algo no card mudou (texto, linha nova, linha tirada).</summary>
    public event EventHandler? Changed;

    public int CardIndex { get; }

    public int Number => CardIndex + 1;

    public int TotalCards { get; }

    public string? PrintName { get; }

    /// <summary>A obs do JSON é um objeto por fluxo: não vai para o formulário.</summary>
    public bool ObsPerFlow { get; }

    /// <summary>Fluxos com parâmetros próprios (<c>params_por_fluxo</c>), que ficam no JSON.</summary>
    public IReadOnlyList<string> ParamsPerFlow { get; }

    public string Secao
    {
        get => _secao;
        set => Set(ref _secao, value);
    }

    public string Titulo
    {
        get => _titulo;
        set
        {
            if (Set(ref _titulo, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public string Evento
    {
        get => _evento;
        set
        {
            if (Set(ref _evento, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public string Obs
    {
        get => _obs;
        set => Set(ref _obs, value);
    }

    public ObservableCollection<FieldDraft> Params { get; } = [];

    public ObservableCollection<VariationDraft> Variacoes { get; } = [];

    /// <summary>Título como o relatório mostra: o título, ou o evento.</summary>
    public string DisplayTitle => Titulo.Trim().Length == 0 ? Evento : Titulo;

    public string? EventoIssue
    {
        get => _eventoIssue;
        private set => SetProperty(ref _eventoIssue, value);
    }

    /// <summary>O que impede gravar ("params: o parâmetro x aparece duas vezes"). Avisos não entram.</summary>
    public IReadOnlyList<string> Problems
    {
        get => _problems;
        private set
        {
            _problems = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasProblems));
            OnPropertyChanged(nameof(ProblemsText));
        }
    }

    public bool HasProblems => Problems.Count > 0;

    public string ProblemsText => string.Join("\n", Problems);

    /// <summary>Retrato do formulário, para saber se mudou desde o disco.</summary>
    public string Signature => string.Join(
        "\u0002",
        new[] { Secao, Titulo, Evento, Obs, string.Join("\u0003", Params.Select(f => f.Signature)) }
            .Concat(Variacoes.Select(v => string.Join("\u0003", v.Fields.Select(f => f.Signature)))));

    /// <summary>O que a busca do editor olha.</summary>
    public bool Matches(string term) =>
        string.IsNullOrWhiteSpace(term)
        || new[] { Secao, Titulo, Evento, Obs }.Concat(Params.Concat(Variacoes.SelectMany(v => v.Fields)).SelectMany(f => new[] { f.Key, f.Value }))
            .Any(s => s.Contains(term.Trim(), StringComparison.OrdinalIgnoreCase));

    public FieldDraft AddParam()
    {
        var field = new FieldDraft();
        AddField(Params, field);
        return field;
    }

    public void RemoveParam(FieldDraft field) => Params.Remove(field);

    public VariationDraft AddVariationRow()
    {
        var variation = new VariationDraft();
        AddField(variation.Fields, new FieldDraft());
        AddVariation(variation);
        return variation;
    }

    public void RemoveVariation(VariationDraft variation) => Variacoes.Remove(variation);

    public static FieldDraft AddFieldTo(CardDraft card, VariationDraft variation)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(variation);
        var field = new FieldDraft();
        card.AddField(variation.Fields, field);
        return field;
    }

    private void AddVariation(VariationDraft variation)
    {
        variation.Fields.CollectionChanged += Collection_Changed;
        Variacoes.Add(variation);
    }

    private void AddField(ObservableCollection<FieldDraft> target, FieldDraft field)
    {
        field.PropertyChanged += Field_PropertyChanged;
        target.Add(field);
    }

    private void Field_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FieldDraft.Key) or nameof(FieldDraft.Value) or nameof(FieldDraft.IsJson))
        {
            Touch();
        }
    }

    private void Collection_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (var item in e.NewItems.OfType<FieldDraft>())
            {
                item.PropertyChanged -= Field_PropertyChanged;
                item.PropertyChanged += Field_PropertyChanged;
            }
        }

        Touch();
    }

    private bool Set(ref string field, string value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetProperty(ref field, value ?? string.Empty, name))
        {
            return false;
        }

        Touch();
        return true;
    }

    private void Touch()
    {
        if (_suspend)
        {
            return;
        }

        Validate();
        OnPropertyChanged(nameof(Signature));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A parte da validação do motor que não precisa do arquivo, campo a campo.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        EventoIssue = Evento.Trim().Length == 0 ? "O evento não pode ficar vazio." : null;
        if (EventoIssue is not null)
        {
            problems.Add(EventoIssue);
        }

        ValidateGroup(Params, "params", problems);
        var n = 1;
        foreach (var v in Variacoes)
        {
            ValidateGroup(v.Fields, $"variação {n++}", problems);
        }

        Problems = problems;
        return problems;
    }

    private static void ValidateGroup(IEnumerable<FieldDraft> fields, string group, List<string> problems)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in fields)
        {
            var key = f.Key.Trim();
            f.KeyIssue = null;
            f.ValueIssue = null;
            f.ValueBlocking = false;
            if (f.IsBlank)
            {
                continue;
            }

            if (key.Length == 0)
            {
                f.KeyIssue = "Há um parâmetro sem nome.";
            }
            else if (!seen.Add(key))
            {
                f.KeyIssue = $"O parâmetro {key} aparece duas vezes.";
            }

            if (f.IsJson && !IsValidJson(f.Value))
            {
                f.ValueIssue = $"O valor de {(key.Length == 0 ? "um parâmetro" : key)} precisa ser um JSON válido (lista ou objeto).";
                f.ValueBlocking = true;
            }
            else if (!f.IsJson && ReportValueRules.UnknownToken(f.Value) is { } unknown)
            {
                f.ValueIssue = unknown.Suggestion is { } s
                    ? $"{unknown.Token} não é uma regra. Quis dizer {s}?"
                    : $"{unknown.Token} não é uma regra: vai ser comparado como texto.";
            }

            if (f.KeyIssue is not null)
            {
                problems.Add($"{group}: {f.KeyIssue}");
            }

            if (f.ValueBlocking)
            {
                problems.Add($"{group}: {f.ValueIssue}");
            }
        }
    }

    private static bool IsValidJson(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>O <c>card</c> do <c>report.card_update</c> e de cada item do <c>report.cards_update</c>.</summary>
    public Dictionary<string, object?> ToRpc()
    {
        if (Validate() is { Count: > 0 } problems)
        {
            throw new InvalidOperationException(problems[0]);
        }

        var card = new Dictionary<string, object?>
        {
            ["secao"] = Secao,
            ["titulo"] = Titulo,
            ["evento"] = Evento,
            // Linha sem chave e sem valor sai: "Adicionar" não vira erro.
            ["params"] = Params.Where(f => !f.IsBlank).Select(Pair).ToList(),
            ["variacoes"] = Variacoes
                .Select(v => v.Fields.Where(f => !f.IsBlank).Select(Pair).ToList())
                .Where(v => v.Count > 0)
                .ToList(),
        };
        if (!ObsPerFlow)
        {
            card["obs"] = Obs;
        }

        return card;
    }

    private static Dictionary<string, object?> Pair(FieldDraft f) => new()
    {
        ["key"] = f.Key.Trim(),
        ["value"] = f.IsJson ? JsonDocument.Parse(f.Value).RootElement.Clone() : f.Value,
    };
}
