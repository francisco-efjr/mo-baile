using CommunityToolkit.Mvvm.ComponentModel;
using MoBaile.Core.Dto;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// O Page Object da sessão: os dois editores (páginas e localizadores), a
/// estratégia de seletor e o último passo gravado. Vive no app, e não numa
/// tela: o Espelho grava e a tela Page Objects mostra e salva o mesmo texto.
/// </summary>
public sealed class PageObjectState : ObservableObject
{
    private string _actionsCode = string.Empty;
    private string _locatorsCode = string.Empty;
    private string _savedActions = string.Empty;
    private string _savedLocators = string.Empty;
    private string _strategy = "auto";
    private CodegenRecordResult? _lastRecorded;
    private DateTimeOffset? _savedAt;

    /// <summary>Código das ações (<c>pages/&lt;chave&gt;.py</c>), sempre com <c>\n</c>.</summary>
    public string ActionsCode
    {
        get => _actionsCode;
        set
        {
            if (SetProperty(ref _actionsCode, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsDirty));
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Código dos localizadores (<c>locators/&lt;chave&gt;.py</c>).</summary>
    public string LocatorsCode
    {
        get => _locatorsCode;
        set
        {
            if (SetProperty(ref _locatorsCode, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsDirty));
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>auto, id, xpath ou position (o nome do motor).</summary>
    public string Strategy
    {
        get => _strategy;
        set => SetProperty(ref _strategy, LocatorStrategies.All.Contains(value) ? value : "auto");
    }

    /// <summary>Mudou desde o último salvar (ou desde que abriu do disco).</summary>
    public bool IsDirty => _actionsCode != _savedActions || _locatorsCode != _savedLocators;

    public bool IsEmpty => _actionsCode.Length == 0 && _locatorsCode.Length == 0;

    /// <summary>O texto dos editores já corresponde aos arquivos no disco (salvo ou aberto de lá).</summary>
    public bool MatchesDisk { get; private set; }

    public DateTimeOffset? SavedAt
    {
        get => _savedAt;
        private set => SetProperty(ref _savedAt, value);
    }

    public CodegenRecordResult? LastRecorded
    {
        get => _lastRecorded;
        private set
        {
            if (SetProperty(ref _lastRecorded, value))
            {
                OnPropertyChanged(nameof(LastRecordedSummary));
            }
        }
    }

    /// <summary>"Passo 3 gravado: btn_entrar · ID · com.app:id/entrar".</summary>
    public string? LastRecordedSummary => LastRecorded is { } r ? Summarize(r) : null;

    public static string Summarize(CodegenRecordResult r)
    {
        var numero = r.StepNum ?? r.StepCount;
        var chosen = r.Alternatives.Count > 0 ? r.Alternatives[0] : null;
        var strategy = LocatorStrategies.Label(chosen?.Strategy ?? r.Strategy ?? string.Empty);
        var value = chosen?.Value;
        var line = $"Passo {numero} gravado: {r.VarName} · {strategy}";
        return string.IsNullOrEmpty(value) ? line : $"{line} · {value}";
    }

    /// <summary>Acrescenta o passo aos dois editores, como o Mac e a interface Tk.</summary>
    public void Append(CodegenRecordResult recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        LocatorsCode = AppendBlock(LocatorsCode, recorded.ObjectCode);
        ActionsCode = AppendBlock(ActionsCode, recorded.ActionCode);
        LastRecorded = recorded;
        MatchesDisk = false;
    }

    private static string AppendBlock(string current, string block) =>
        string.IsNullOrEmpty(block) ? current : current + block.ReplaceLineEndings("\n") + "\n";

    /// <summary>O que está nos editores foi gravado agora.</summary>
    public void MarkSaved(DateTimeOffset when)
    {
        _savedActions = _actionsCode;
        _savedLocators = _locatorsCode;
        MatchesDisk = true;
        SavedAt = when;
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>Troca o texto pelo dos arquivos do disco (abrir pela árvore).</summary>
    public void LoadFromDisk(string actions, string locators)
    {
        ActionsCode = actions;
        LocatorsCode = locators;
        _savedActions = _actionsCode;
        _savedLocators = _locatorsCode;
        MatchesDisk = true;
        OnPropertyChanged(nameof(IsDirty));
    }

    public void Clear()
    {
        ActionsCode = string.Empty;
        LocatorsCode = string.Empty;
        _savedActions = string.Empty;
        _savedLocators = string.Empty;
        LastRecorded = null;
        MatchesDisk = false;
        OnPropertyChanged(nameof(IsDirty));
    }
}
