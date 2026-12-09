using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>Um arquivo da árvore Projeto aberto numa aba. Guarda separador e BOM para gravar igual.</summary>
public sealed class EditorDocument : ObservableObject
{
    private WorkspaceFile _file;
    private string _text;
    private bool _hasConflict;
    private DateTimeOffset? _savedAt;

    public EditorDocument(WorkspaceFile file)
    {
        _file = file ?? throw new ArgumentNullException(nameof(file));
        _text = file.Text;
    }

    public WorkspaceFile File
    {
        get => _file;
        private set => SetProperty(ref _file, value);
    }

    public string Path => File.Path;

    public string Title => Path.Contains('/', StringComparison.Ordinal) ? Path[(Path.LastIndexOf('/') + 1)..] : Path;

    public bool ReadOnly => File.ReadOnly;

    /// <summary>Texto do editor, sempre com <c>\n</c>.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, (value ?? string.Empty).ReplaceLineEndings("\n")))
            {
                OnPropertyChanged(nameof(IsDirty));
                OnPropertyChanged(nameof(TabTitle));
            }
        }
    }

    public bool IsDirty => _text != File.Text;

    /// <summary>"• tela.py" quando há mudança não salva.</summary>
    public string TabTitle => IsDirty ? $"• {Title}" : Title;

    /// <summary>Outro programa gravou depois que abriu: perguntar Recarregar ou Sobrescrever.</summary>
    public bool HasConflict
    {
        get => _hasConflict;
        internal set => SetProperty(ref _hasConflict, value);
    }

    public DateTimeOffset? SavedAt
    {
        get => _savedAt;
        private set => SetProperty(ref _savedAt, value);
    }

    /// <summary>Gravou <paramref name="sentText"/>; o que foi digitado depois continua sujo.</summary>
    internal void Saved(string sentText, long? mtimeNs, DateTimeOffset when)
    {
        File = File with { Text = sentText, MtimeNs = mtimeNs };
        SavedAt = when;
        HasConflict = false;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(TabTitle));
    }

    internal void Reloaded(WorkspaceFile file)
    {
        File = file;
        HasConflict = false;
        Text = file.Text;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(ReadOnly));
    }
}

/// <summary>O que aconteceu ao salvar.</summary>
public enum SaveOutcome
{
    Saved,

    /// <summary>Os arquivos do Page Object já existem no disco e não vieram de lá: confirmar antes.</summary>
    NeedsOverwriteConfirm,

    /// <summary>O arquivo mudou no disco depois de aberto (<c>file_changed</c>).</summary>
    Conflict,
    Failed,
    Nothing,
}

/// <summary>
/// Page Objects: a árvore Projeto (<c>pages</c>, <c>locators</c>, <c>flows</c>), os
/// dois editores do Page Object da sessão (alimentados pelo Gravar como passo) e
/// os arquivos abertos da árvore em abas. Espelha a aba Page Objects do Mac.
/// </summary>
public sealed class WorkspaceViewModel : PageViewModel
{
    public const string DefaultKey = "minha_tela_objs";

    private string _pageObjectsKey = DefaultKey;
    private string? _treeRoot;
    private bool _treeTruncated;
    private bool _treeExists = true;
    private EditorDocument? _activeFile;
    private bool _sideBySide = true;
    private bool _showLocators;
    private string? _notice;
    private readonly HashSet<string> _treeFiles = new(StringComparer.Ordinal);

    public WorkspaceViewModel(EngineSession session, PageObjectState pageObjects)
        : base(session)
    {
        PageObjects = pageObjects ?? throw new ArgumentNullException(nameof(pageObjects));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        ClearCommand = new AsyncRelayCommand(ClearAsync);
        LoadStepsCommand = new AsyncRelayCommand(LoadStepsAsync);
        PageObjects.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PageObjectState.IsDirty) or nameof(PageObjectState.IsEmpty))
            {
                OnPropertyChanged(nameof(HasUnsavedChanges));
                OnPropertyChanged(nameof(PageObjectTabTitle));
            }
        };
        OpenFiles.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    public PageObjectState PageObjects { get; }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand ClearCommand { get; }

    public IAsyncRelayCommand LoadStepsCommand { get; }

    // ---- Árvore Projeto ----

    public ObservableCollection<WorkspaceNode> Tree { get; } = [];

    public string? TreeRoot
    {
        get => _treeRoot;
        private set => SetProperty(ref _treeRoot, value);
    }

    public bool TreeTruncated
    {
        get => _treeTruncated;
        private set => SetProperty(ref _treeTruncated, value);
    }

    /// <summary>A árvore está vazia: explica onde os arquivos vão aparecer.</summary>
    public string? TreeEmptyText => Tree.Count > 0 ? null
        : _treeExists
            ? "Ainda não há pages, locators nem flows. Salve um Page Object para começar."
            : $"A pasta {TreeRoot} ainda não existe. Ela é criada no primeiro Salvar.";

    /// <summary>Nome dos arquivos do Page Object (<c>engine.info</c>).</summary>
    public string PageObjectsKey
    {
        get => _pageObjectsKey;
        private set
        {
            if (SetProperty(ref _pageObjectsKey, value))
            {
                OnPropertyChanged(nameof(ActionsPath));
                OnPropertyChanged(nameof(LocatorsPath));
                OnPropertyChanged(nameof(PageObjectTabTitle));
            }
        }
    }

    public string ActionsPath => $"pages/{PageObjectsKey}.py";

    public string LocatorsPath => $"locators/{PageObjectsKey}.py";

    public string PageObjectTabTitle => PageObjects.IsDirty && !PageObjects.IsEmpty ? $"• {PageObjectsKey}.py" : $"{PageObjectsKey}.py";

    /// <summary>Lê a chave do Page Object e a árvore.</summary>
    public async Task RefreshAsync()
    {
        await GuardAsync(async () =>
        {
            var info = await Session.CallAsync<PageObjectsInfo>("engine.info").ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(info.PageObjectsKey))
            {
                PageObjectsKey = info.PageObjectsKey;
            }
        }).ConfigureAwait(true);
        await LoadTreeAsync().ConfigureAwait(true);
    }

    public Task LoadTreeAsync() => GuardAsync(async () =>
    {
        var tree = await Session.CallAsync<WorkspaceTree>("workspace.tree").ConfigureAwait(true);
        TreeRoot = tree.Root;
        TreeTruncated = tree.Truncated;
        _treeExists = tree.Exists;
        HomeViewModel.Replace(Tree, tree.Nodes.ToList());
        _treeFiles.Clear();
        Collect(tree.Nodes);
        OnPropertyChanged(nameof(TreeEmptyText));
    });

    private void Collect(IEnumerable<WorkspaceNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsDirectory)
            {
                Collect(node.Items);
            }
            else
            {
                _treeFiles.Add(node.Path);
            }
        }
    }

    // ---- Abas ----

    public ObservableCollection<EditorDocument> OpenFiles { get; } = [];

    /// <summary>Aba ativa; nulo é a aba do Page Object da sessão.</summary>
    public EditorDocument? ActiveFile
    {
        get => _activeFile;
        set
        {
            if (SetProperty(ref _activeFile, value))
            {
                OnPropertyChanged(nameof(IsPageObjectActive));
            }
        }
    }

    public bool IsPageObjectActive => ActiveFile is null;

    /// <summary>Os dois editores lado a lado (senão, um de cada vez).</summary>
    public bool SideBySide
    {
        get => _sideBySide;
        set => SetProperty(ref _sideBySide, value);
    }

    /// <summary>Sem lado a lado: mostra os localizadores em vez das páginas.</summary>
    public bool ShowLocators
    {
        get => _showLocators;
        set => SetProperty(ref _showLocators, value);
    }

    /// <summary>Recado da última ação (salvo, aberto, erro de leitura).</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    /// <summary>
    /// Abre um arquivo da árvore. Os dois do Page Object da sessão vão para os
    /// editores dele (lidos do disco se os editores estiverem vazios); o resto, numa aba.
    /// </summary>
    public async Task OpenAsync(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        if (path == ActionsPath || path == LocatorsPath)
        {
            ShowLocators = path == LocatorsPath;
            ActiveFile = null;
            if (PageObjects.IsEmpty)
            {
                var actions = await ReadOrEmptyAsync(ActionsPath).ConfigureAwait(true);
                var locators = await ReadOrEmptyAsync(LocatorsPath).ConfigureAwait(true);
                PageObjects.LoadFromDisk(actions, locators);
            }

            return;
        }

        if (OpenFiles.FirstOrDefault(d => d.Path == path) is { } open)
        {
            ActiveFile = open;
            return;
        }

        await GuardAsync(async () =>
        {
            var file = await Session.CallAsync<WorkspaceFile>(
                "workspace.read", new Dictionary<string, object?> { ["path"] = path }).ConfigureAwait(true);
            // Dois cliques rápidos não abrem duas abas.
            var doc = OpenFiles.FirstOrDefault(d => d.Path == path);
            if (doc is null)
            {
                doc = new EditorDocument(file);
                doc.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(EditorDocument.IsDirty))
                    {
                        OnPropertyChanged(nameof(HasUnsavedChanges));
                    }
                };
                OpenFiles.Add(doc);
            }

            ActiveFile = doc;
        }).ConfigureAwait(true);
    }

    private async Task<string> ReadOrEmptyAsync(string path)
    {
        if (!_treeFiles.Contains(path))
        {
            return string.Empty;
        }

        try
        {
            var file = await Session.CallAsync<WorkspaceFile>(
                "workspace.read", new Dictionary<string, object?> { ["path"] = path }).ConfigureAwait(true);
            return file.Text;
        }
        catch (EngineException exc)
        {
            Notice = $"Não deu para abrir {path}: {exc.Message}";
            return string.Empty;
        }
    }

    /// <summary>Fecha a aba. Com mudança não salva, só fecha com <paramref name="discard"/> (a tela pergunta).</summary>
    public bool Close(EditorDocument doc, bool discard = false)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.IsDirty && !discard)
        {
            return false;
        }

        var index = OpenFiles.IndexOf(doc);
        OpenFiles.Remove(doc);
        if (ReferenceEquals(ActiveFile, doc))
        {
            ActiveFile = OpenFiles.Count == 0 ? null : OpenFiles[Math.Clamp(index - 1, 0, OpenFiles.Count - 1)];
        }

        return true;
    }

    // ---- Salvar ----

    /// <summary>Algo mudou e não foi salvo (a tela pergunta antes de sair).</summary>
    public bool HasUnsavedChanges => (PageObjects.IsDirty && !PageObjects.IsEmpty) || OpenFiles.Any(d => d.IsDirty);

    /// <summary>Salva a aba ativa (Ctrl+S).</summary>
    public Task<SaveOutcome> SaveActiveAsync(bool overwrite = false) =>
        ActiveFile is { } doc ? SaveFileAsync(doc, overwrite) : SavePageObjectAsync(overwrite);

    /// <summary>
    /// <c>codegen.save</c> com o texto dos editores (o que está na tela é o que vale).
    /// Se os arquivos já existem no disco e o texto não veio de lá, pede confirmação.
    /// </summary>
    public async Task<SaveOutcome> SavePageObjectAsync(bool overwrite = false)
    {
        if (PageObjects.IsEmpty)
        {
            Notice = "Nada para salvar: os dois editores estão vazios.";
            return SaveOutcome.Nothing;
        }

        if (!overwrite && !PageObjects.MatchesDisk && (_treeFiles.Contains(ActionsPath) || _treeFiles.Contains(LocatorsPath)))
        {
            return SaveOutcome.NeedsOverwriteConfirm;
        }

        var actions = PageObjects.ActionsCode;
        var locators = PageObjects.LocatorsCode;
        CodegenSaved? saved = null;
        var ok = await GuardAsync(async () =>
        {
            saved = await Session.CallAsync<CodegenSaved>(
                "codegen.save",
                new Dictionary<string, object?>
                {
                    ["key"] = PageObjectsKey,
                    ["actions_code"] = actions,
                    ["locators_code"] = locators,
                }).ConfigureAwait(true);
        }).ConfigureAwait(true);
        if (!ok || saved is null)
        {
            return SaveOutcome.Failed;
        }

        // Só marca como salvo o texto que foi enviado (digitou durante o salvar = continua sujo).
        if (PageObjects.ActionsCode == actions && PageObjects.LocatorsCode == locators)
        {
            PageObjects.MarkSaved(DateTimeOffset.Now);
        }

        Notice = $"Salvo em {saved.Directory}";
        await LoadTreeAsync().ConfigureAwait(true);
        return SaveOutcome.Saved;
    }

    /// <summary>
    /// <c>workspace.write</c> com o separador e o BOM do arquivo. Sem <paramref name="overwrite"/>,
    /// manda o <c>mtime_ns</c> lido: se outro editor gravou no meio, vira conflito.
    /// </summary>
    public async Task<SaveOutcome> SaveFileAsync(EditorDocument doc, bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.ReadOnly)
        {
            Notice = $"{doc.Path} é somente leitura: o arquivo não é UTF-8.";
            return SaveOutcome.Nothing;
        }

        var text = doc.Text;
        var parameters = new Dictionary<string, object?>
        {
            ["path"] = doc.Path,
            ["text"] = text,
            ["line_separator"] = doc.File.LineSeparator,
            ["bom"] = doc.File.Bom,
        };
        if (!overwrite && doc.File.MtimeNs is { } mtime)
        {
            parameters["expected_mtime_ns"] = mtime;
        }

        IsBusy = true;
        Error = null;
        try
        {
            var written = await Session.CallAsync<WorkspaceWrite>("workspace.write", parameters).ConfigureAwait(true);
            doc.Saved(text, written.MtimeNs, DateTimeOffset.Now);

            Notice = $"Salvo {doc.Path}";
            return SaveOutcome.Saved;
        }
        catch (EngineException exc) when (exc.Code == "file_changed")
        {
            doc.HasConflict = true;
            Notice = $"{doc.Path} mudou no disco depois de aberto.";
            return SaveOutcome.Conflict;
        }
        catch (EngineException exc)
        {
            Error = exc.Message;
            return SaveOutcome.Failed;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Relê do disco e descarta o que estava na aba (conflito: Recarregar, ou o botão Recarregar).</summary>
    public Task ReloadAsync(EditorDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return GuardAsync(async () =>
        {
            var file = await Session.CallAsync<WorkspaceFile>(
                "workspace.read", new Dictionary<string, object?> { ["path"] = doc.Path }).ConfigureAwait(true);
            doc.Reloaded(file);
            Notice = $"Recarregado {doc.Path}";
        });
    }

    /// <summary>Salva tudo o que está sujo (o "Salvar" da pergunta ao sair). Devolve se não sobrou nada sujo.</summary>
    public async Task<bool> SaveAllAsync()
    {
        if (PageObjects.IsDirty && !PageObjects.IsEmpty
            && await SavePageObjectAsync(overwrite: true).ConfigureAwait(true) != SaveOutcome.Saved)
        {
            return false;
        }

        foreach (var doc in OpenFiles.Where(d => d.IsDirty).ToList())
        {
            if (await SaveFileAsync(doc).ConfigureAwait(true) != SaveOutcome.Saved)
            {
                ActiveFile = doc;
                return false;
            }
        }

        return !HasUnsavedChanges;
    }

    /// <summary>Descarta o que não foi salvo nas abas (o Page Object da sessão fica em memória).</summary>
    public void DiscardOpenFiles()
    {
        foreach (var doc in OpenFiles.Where(d => d.IsDirty).ToList())
        {
            Close(doc, discard: true);
        }
    }

    // ---- Passos e estrutura ----

    public ObservableCollection<CodegenStep> Steps { get; } = [];

    /// <summary><c>codegen.steps</c>: a tabela Estrutura do fluxo.</summary>
    public Task LoadStepsAsync() => GuardAsync(async () =>
    {
        var list = await Session.CallAsync<CodegenStepList>("codegen.steps").ConfigureAwait(true);
        HomeViewModel.Replace(Steps, list.Steps.ToList());
        OnPropertyChanged(nameof(StructureHeader));
    });

    public string StructureHeader => $"{PageObjectsKey} · {(Steps.Count == 1 ? "1 passo" : $"{Steps.Count} passos")}";

    /// <summary>Resumo para copiar: uma linha por passo.</summary>
    public string StructureSummary() => string.Join(
        "\n",
        new[] { StructureHeader }.Concat(Steps.Select(s => $"{s.StepNum}. {s.ActionLabel} {s.ElementLabel} · {s.StrategyLabel} · {s.SelectorLabel}")));

    /// <summary>Limpa os passos do motor e os dois editores.</summary>
    private Task ClearAsync() => GuardAsync(async () =>
    {
        await Session.CallAsync("codegen.reset").ConfigureAwait(true);
        PageObjects.Clear();
        Steps.Clear();
        OnPropertyChanged(nameof(StructureHeader));
        Notice = "Passos e código limpos.";
    });
}
