using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Editor da spec inteira (<c>report.cards</c> / <c>report.cards_update</c>). O que está
/// no disco fica guardado como retrato de cada card; só os cards diferentes vão para o
/// motor, numa gravação só (é o que conserta um rascunho com vários cards inválidos).
/// </summary>
public sealed partial class ReportSpecEditorViewModel : PageViewModel
{
    private readonly Dictionary<int, string> _saved = [];
    private string? _specPath;
    private string? _specError;
    private string? _printsDir;
    private string? _projeto;
    private CardDraft? _selected;
    private string _search = string.Empty;
    private string? _notice;

    public ReportSpecEditorViewModel(EngineSession session)
        : base(session)
    {
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave);
        DiscardCommand = new RelayCommand(Discard, () => IsDirty);
    }

    /// <summary>Gravou: a spec relida, para o Relatório atualizar o resumo e reauditar.</summary>
    public event Action<ReportSpec>? SpecSaved;

    public IAsyncRelayCommand SaveCommand { get; }

    public IRelayCommand DiscardCommand { get; }

    public ObservableCollection<CardDraft> Cards { get; } = [];

    /// <summary>Os cards que passam na busca.</summary>
    public ObservableCollection<CardDraft> FilteredCards { get; } = [];

    public IReadOnlyList<FlowLabel> Fluxos { get; private set; } = [];

    public string? SpecPath
    {
        get => _specPath;
        private set
        {
            if (SetProperty(ref _specPath, value))
            {
                OnPropertyChanged(nameof(IsLoaded));
                OnPropertyChanged(nameof(Header));
            }
        }
    }

    public bool IsLoaded => SpecPath is not null;

    public string Header => SpecPath is null
        ? "Abra uma spec para editar os cards."
        : $"{_projeto ?? PathText.FileNameWithoutExtension(SpecPath)} · {Cards.Count} cards · {PathText.FileName(SpecPath)}";

    /// <summary>Validação do motor sobre o que está no disco; nulo quando a spec vale.</summary>
    public string? SpecError
    {
        get => _specError;
        private set
        {
            if (SetProperty(ref _specError, value))
            {
                OnPropertyChanged(nameof(HasSpecError));
                OnPropertyChanged(nameof(InvalidCardIndex));
            }
        }
    }

    public bool HasSpecError => !string.IsNullOrEmpty(SpecError);

    [GeneratedRegex(@"card (\d+)")]
    private static partial Regex CardNumberRegex();

    /// <summary>O card que a validação do motor aponta ("card 3: …"), a partir de 0.</summary>
    public int? InvalidCardIndex => SpecError is { } e && CardNumberRegex().Match(e) is { Success: true } m
        && int.TryParse(m.Groups[1].Value, out var n) ? n - 1 : null;

    public CardDraft? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(SelectedPrintPath));
            }
        }
    }

    public bool HasSelection => Selected is not null;

    /// <summary>Caminho do print do card escolhido, quando a spec diz a pasta.</summary>
    public string? SelectedPrintPath => PrintPath(Selected);

    public string? PrintPath(CardDraft? card) =>
        _printsDir is null || string.IsNullOrEmpty(card?.PrintName) ? null : PathText.Combine(_printsDir, card.PrintName);

    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? string.Empty))
            {
                ApplySearch();
            }
        }
    }

    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public bool IsDirty => Cards.Any(IsDirtyCard);

    public int DirtyCount => Cards.Count(IsDirtyCard);

    /// <summary>Só o que mudou barra o Salvar: card intocado com problema já estava assim no disco.</summary>
    public bool CanSave => IsDirty && Cards.Where(IsDirtyCard).All(c => !c.HasProblems);

    public string DirtyLine => DirtyCount switch
    {
        0 => "Nada alterado.",
        1 => "1 card alterado.",
        var n => $"{n} cards alterados.",
    };

    public bool IsDirtyCard(CardDraft card) =>
        card is not null && _saved.TryGetValue(card.CardIndex, out var saved) && saved != card.Signature;

    /// <summary><c>report.cards</c>: abre a spec, inclusive rascunho que ainda não valida.</summary>
    public Task LoadAsync(string specPath) => GuardAsync(async () =>
    {
        var payload = await Session.CallAsync<ReportCardsPayload>(
            "report.cards", new Dictionary<string, object?> { ["spec_path"] = specPath }).ConfigureAwait(true);
        Apply(payload, keepSelection: false);
        Notice = null;
    });

    private void Apply(ReportCardsPayload payload, bool keepSelection)
    {
        var selectedIndex = keepSelection ? Selected?.CardIndex : null;
        foreach (var old in Cards)
        {
            old.Changed -= Card_Changed;
        }

        _saved.Clear();
        var drafts = payload.Cards.Select(c => new CardDraft(c)).ToList();
        foreach (var d in drafts)
        {
            _saved[d.CardIndex] = d.Signature;
            d.Changed += Card_Changed;
        }

        HomeViewModel.Replace(Cards, drafts);
        _projeto = payload.Projeto;
        _printsDir = payload.PrintsDir;
        Fluxos = payload.Fluxos;
        SpecPath = payload.Path;
        SpecError = payload.SpecError;
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(Fluxos));
        ApplySearch();
        Selected = drafts.FirstOrDefault(d => d.CardIndex == (selectedIndex ?? InvalidCardIndex ?? 0)) ?? drafts.FirstOrDefault();
        RaiseDirty();
    }

    private void Card_Changed(object? sender, EventArgs e) => RaiseDirty();

    private void RaiseDirty()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(DirtyCount));
        OnPropertyChanged(nameof(DirtyLine));
        OnPropertyChanged(nameof(CanSave));
        SaveCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        CardStateChanged?.Invoke();
    }

    /// <summary>Mudou o estado de algum card (sujo ou com problema): a lista redesenha os marcadores.</summary>
    public event Action? CardStateChanged;

    private void ApplySearch() => HomeViewModel.Replace(FilteredCards, Cards.Where(c => c.Matches(Search)).ToList());

    /// <summary>Grava os cards alterados (<c>report.cards_update</c>) e relê a spec.</summary>
    public async Task SaveAsync()
    {
        if (SpecPath is null || !IsDirty)
        {
            return;
        }

        List<Dictionary<string, object?>> edited;
        try
        {
            edited = Cards.Where(IsDirtyCard)
                .Select(c => new Dictionary<string, object?> { ["card_index"] = c.CardIndex, ["card"] = c.ToRpc() })
                .ToList();
        }
        catch (InvalidOperationException exc)
        {
            Error = exc.Message;
            return;
        }

        await GuardAsync(async () =>
        {
            var payload = await Session.CallAsync<ReportCardsPayload>(
                "report.cards_update", new Dictionary<string, object?> { ["spec_path"] = SpecPath, ["cards"] = edited }).ConfigureAwait(true);
            Apply(payload, keepSelection: true);
            Notice = edited.Count == 1 ? "1 card gravado na spec." : $"{edited.Count} cards gravados na spec.";
            if (payload.Spec is { } spec)
            {
                SpecSaved?.Invoke(spec);
            }
        }).ConfigureAwait(true);
    }

    /// <summary>Volta ao que está no disco.</summary>
    public void Discard()
    {
        if (SpecPath is not null)
        {
            _ = LoadAsync(SpecPath);
        }
    }
}

/// <summary>
/// Inspector de um card a partir de um resultado da auditoria (<c>report.card</c> /
/// <c>report.card_update</c>): corrigir o esperado sem abrir o editor da spec inteira.
/// </summary>
public sealed class ReportCardInspectorViewModel : PageViewModel
{
    private CardDraft? _card;
    private string? _savedSignature;
    private string? _specPath;

    public ReportCardInspectorViewModel(EngineSession session)
        : base(session)
    {
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave);
    }

    public event Action<ReportSpec>? SpecSaved;

    public IAsyncRelayCommand SaveCommand { get; }

    public CardDraft? Card
    {
        get => _card;
        private set
        {
            if (_card is not null)
            {
                _card.Changed -= Card_Changed;
            }

            if (SetProperty(ref _card, value))
            {
                if (value is not null)
                {
                    value.Changed += Card_Changed;
                }

                OnPropertyChanged(nameof(IsOpen));
                Card_Changed(this, EventArgs.Empty);
            }
        }
    }

    public bool IsOpen => Card is not null;

    public bool IsDirty => Card is not null && Card.Signature != _savedSignature;

    public bool CanSave => IsDirty && Card is { HasProblems: false };

    private void Card_Changed(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        SaveCommand.NotifyCanExecuteChanged();
    }

    public Task OpenAsync(string specPath, int cardIndex) => GuardAsync(async () =>
    {
        var card = await Session.CallAsync<ReportCardPayload>(
            "report.card", new Dictionary<string, object?> { ["spec_path"] = specPath, ["card_index"] = cardIndex }).ConfigureAwait(true);
        _specPath = specPath;
        var draft = new CardDraft(card);
        _savedSignature = draft.Signature;
        Card = draft;
    });

    public void Close() => Card = null;

    public async Task SaveAsync()
    {
        if (Card is not { } card || _specPath is null)
        {
            return;
        }

        Dictionary<string, object?> rpc;
        try
        {
            rpc = card.ToRpc();
        }
        catch (InvalidOperationException exc)
        {
            Error = exc.Message;
            return;
        }

        await GuardAsync(async () =>
        {
            var updated = await Session.CallAsync<ReportCardUpdated>(
                "report.card_update",
                new Dictionary<string, object?> { ["spec_path"] = _specPath, ["card_index"] = card.CardIndex, ["card"] = rpc }).ConfigureAwait(true);
            if (updated.Card is { } saved)
            {
                var draft = new CardDraft(saved);
                _savedSignature = draft.Signature;
                Card = draft;
            }

            if (updated.Spec is { } spec)
            {
                SpecSaved?.Invoke(spec);
            }
        }).ConfigureAwait(true);
    }
}
