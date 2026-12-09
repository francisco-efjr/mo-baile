using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Controls;
using MoBaile.Core.Dto;
using MoBaile.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace MoBaile.App.Pages;

/// <summary>
/// Page Objects. O view model vive no app: sair da página não perde nada (abas e
/// texto continuam), então a pergunta de "não salvo" fica para fechar a aba e
/// fechar o app. As abas dos arquivos são montadas aqui, a partir de
/// <see cref="WorkspaceViewModel.OpenFiles"/>.
/// </summary>
public sealed partial class WorkspacePage : Page
{
    private bool _syncingTabs;
    private bool _loadingFile;
    private EditorDocument? _shownFile;
    private long _fileTextToken;

    public WorkspacePage()
    {
        InitializeComponent();
    }

    public WorkspaceViewModel ViewModel { get; private set; } = null!;

    private sealed record StrategyOption(string Value, string Label);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Workspace;
        base.OnNavigatedTo(e);
        var options = LocatorStrategies.All.Select(s => new StrategyOption(s, $"Seletor: {LocatorStrategies.Label(s)}")).ToList();
        StrategyBox.ItemsSource = options;
        StrategyBox.SelectedItem = options.First(o => o.Value == ViewModel.PageObjects.Strategy);
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.PageObjects.PropertyChanged += PageObjects_PropertyChanged;
        ViewModel.OpenFiles.CollectionChanged += OpenFiles_CollectionChanged;
        _fileTextToken = FileEditor.RegisterPropertyChangedCallback(CodeEditor.TextProperty, FileEditor_TextChanged);
        SyncTabs();
        ShowActive(animate: false);
        UpdateLayoutMode();
        UpdateSavedText();
        _ = ViewModel.RefreshAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.PageObjects.PropertyChanged -= PageObjects_PropertyChanged;
        ViewModel.OpenFiles.CollectionChanged -= OpenFiles_CollectionChanged;
        FileEditor.UnregisterPropertyChangedCallback(CodeEditor.TextProperty, _fileTextToken);
        Watch(null);
        base.OnNavigatedFrom(e);
    }

    // ---- Ajudantes do x:Bind ----

    public static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility HideWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowIf(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    public static string NodeGlyph(WorkspaceNode node) => node.IsDirectory ? "" : node.Path.EndsWith(".py", StringComparison.Ordinal) ? "" : "";

    public static string StepName(CodegenStep step) => $"Passo {step.StepNum}: {step.ActionLabel} {step.ElementLabel}, {step.StrategyLabel}, {step.SelectorLabel}";

    // ---- Estado ----

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(WorkspaceViewModel.ActiveFile):
                ShowActive(animate: true);
                SelectTabFor(ViewModel.ActiveFile);
                UpdateSavedText();
                break;
            case nameof(WorkspaceViewModel.SideBySide):
            case nameof(WorkspaceViewModel.ShowLocators):
                UpdateLayoutMode();
                break;
        }
    }

    private void PageObjects_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PageObjectState.IsDirty) or nameof(PageObjectState.SavedAt))
        {
            UpdateSavedText();
        }
    }

    private void UpdateSavedText()
    {
        bool dirty;
        DateTimeOffset? at;
        if (ViewModel.ActiveFile is { } doc)
        {
            (dirty, at) = (doc.IsDirty, doc.SavedAt);
        }
        else
        {
            (dirty, at) = (ViewModel.PageObjects.IsDirty && !ViewModel.PageObjects.IsEmpty, ViewModel.PageObjects.SavedAt);
        }

        SavedText.Text = dirty ? "não salvo" : at is { } when ? $"salvo às {when.LocalDateTime:HH:mm}" : string.Empty;
    }

    /// <summary>Lado a lado, ou um editor de cada vez (o seletor pages/locators escolhe).</summary>
    private void UpdateLayoutMode()
    {
        var both = ViewModel.SideBySide;
        var locators = ViewModel.ShowLocators;
        ActionsPane.Visibility = ShowWhen(both || !locators);
        LocatorsPane.Visibility = ShowWhen(both || locators);
        ActionsColumn.Width = both || !locators ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        LocatorsColumn.Width = both || locators ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        EditorsGrid.ColumnSpacing = both ? 12 : 0;
        Grid.SetColumn(LocatorsPane, 1);
        var item = locators ? LocatorsItem : PagesItem;
        if (!item.IsSelected)
        {
            item.IsSelected = true;
        }
    }

    private void FileSwitch_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (ViewModel is not null)
        {
            ViewModel.ShowLocators = sender.SelectedItem == LocatorsItem;
        }
    }

    private void StrategyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StrategyBox.SelectedItem is StrategyOption option && ViewModel is not null)
        {
            ViewModel.PageObjects.Strategy = option.Value;
        }
    }

    private void Editor_CaretMoved(object? sender, (int Line, int Column) caret) => CaretText.Text = $"Ln {caret.Line}, Col {caret.Column}";

    // ---- Abas ----

    private void OpenFiles_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncTabs();

    /// <summary>Uma aba por arquivo aberto, depois da aba fixa do Page Object.</summary>
    private void SyncTabs()
    {
        _syncingTabs = true;
        try
        {
            var docs = ViewModel.OpenFiles.ToList();
            foreach (var tab in Tabs.TabItems.OfType<TabViewItem>().Where(t => t.Tag is EditorDocument d && !docs.Contains(d)).ToList())
            {
                ((EditorDocument)tab.Tag).PropertyChanged -= Doc_PropertyChanged;
                Tabs.TabItems.Remove(tab);
            }

            foreach (var doc in docs.Where(d => TabFor(d) is null))
            {
                var tab = new TabViewItem
                {
                    Header = doc.TabTitle,
                    Tag = doc,
                    IconSource = new FontIconSource { Glyph = NodeGlyph(new WorkspaceNode { Path = doc.Path }) },
                };
                ToolTipService.SetToolTip(tab, doc.Path);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tab, doc.Path);
                doc.PropertyChanged += Doc_PropertyChanged;
                Tabs.TabItems.Add(tab);
            }
        }
        finally
        {
            _syncingTabs = false;
        }

        SelectTabFor(ViewModel.ActiveFile);
    }

    private TabViewItem? TabFor(EditorDocument? doc) =>
        doc is null ? PageObjectTab : Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => ReferenceEquals(t.Tag, doc));

    private void SelectTabFor(EditorDocument? doc)
    {
        if (TabFor(doc) is { } tab && !ReferenceEquals(Tabs.SelectedItem, tab))
        {
            _syncingTabs = true;
            Tabs.SelectedItem = tab;
            _syncingTabs = false;
        }
    }

    private void Doc_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not EditorDocument doc)
        {
            return;
        }

        if (e.PropertyName == nameof(EditorDocument.TabTitle) && TabFor(doc) is { } tab)
        {
            tab.Header = doc.TabTitle;
        }

        if (ReferenceEquals(doc, ViewModel.ActiveFile))
        {
            if (e.PropertyName is nameof(EditorDocument.HasConflict) or nameof(EditorDocument.ReadOnly))
            {
                UpdateFileChrome(doc);
            }
            else if (e.PropertyName == nameof(EditorDocument.Text) && FileEditor.Text != doc.Text)
            {
                LoadFileEditor(doc);
            }

            UpdateSavedText();
        }
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTabs || ViewModel is null)
        {
            return;
        }

        ViewModel.ActiveFile = (Tabs.SelectedItem as TabViewItem)?.Tag as EditorDocument;
    }

    private async void Tabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is not EditorDocument doc || ViewModel.Close(doc))
        {
            return;
        }

        // Suja: Salvar / Descartar / Cancelar.
        var answer = await Ask(
            $"Salvar {doc.Title}?", "Se não salvar, o que você mudou nesta aba se perde.", "Salvar", "Descartar alterações");
        if (answer == ContentDialogResult.Primary)
        {
            if (await SaveAsync(doc) == SaveOutcome.Saved)
            {
                ViewModel.Close(doc);
            }
        }
        else if (answer == ContentDialogResult.Secondary)
        {
            ViewModel.Close(doc, discard: true);
        }
    }

    // ---- Painéis ----

    /// <summary>Troca o painel (Page Object ou arquivo), com uma entrada curta que respeita o movimento reduzido.</summary>
    private void ShowActive(bool animate)
    {
        var doc = ViewModel.ActiveFile;
        Watch(doc);
        var show = doc is null ? PageObjectPanel : (UIElement)FilePanel;
        var hide = doc is null ? (UIElement)FilePanel : PageObjectPanel;
        hide.Visibility = Visibility.Collapsed;
        if (doc is not null)
        {
            LoadFileEditor(doc);
            UpdateFileChrome(doc);
        }

        if (animate && show.Visibility != Visibility.Visible)
        {
            Motion.Reveal(show, true, offsetY: 6);
        }
        else
        {
            show.Visibility = Visibility.Visible;
        }
    }

    private void Watch(EditorDocument? doc) => _shownFile = doc;

    private void LoadFileEditor(EditorDocument doc)
    {
        _loadingFile = true;
        FileEditor.Text = doc.Text;
        _loadingFile = false;
        FileEditor.AccessibleName = $"Editor de {doc.Path}";
    }

    private void UpdateFileChrome(EditorDocument doc)
    {
        FilePath.Text = doc.Path;
        FileEditor.IsReadOnly = doc.ReadOnly;
        ReadOnlyIcon.Visibility = ShowWhen(doc.ReadOnly);
        SaveFileButton.IsEnabled = !doc.ReadOnly;
        ConflictBar.IsOpen = doc.HasConflict;
    }

    private void FileEditor_TextChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (!_loadingFile && _shownFile is { ReadOnly: false } doc)
        {
            doc.Text = FileEditor.Text;
        }
    }

    // ---- Árvore ----

    private async void ProjectTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is WorkspaceNode { IsDirectory: false } node)
        {
            await ViewModel.OpenAsync(node.Path);
        }
    }

    // ---- Salvar ----

    private async void Save_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await SaveAsync(ViewModel.ActiveFile);
    }

    private async void SavePageObject_Click(object sender, RoutedEventArgs e) => await SaveAsync(null);

    private async void SaveFile_Click(object sender, RoutedEventArgs e) => await SaveAsync(ViewModel.ActiveFile);

    /// <summary>Salva o Page Object (nulo) ou o arquivo; pergunta antes de substituir o que está no disco.</summary>
    private async Task<SaveOutcome> SaveAsync(EditorDocument? doc)
    {
        if (doc is not null)
        {
            return await ViewModel.SaveFileAsync(doc);
        }

        var outcome = await ViewModel.SavePageObjectAsync();
        if (outcome == SaveOutcome.NeedsOverwriteConfirm)
        {
            var answer = await Ask(
                "Substituir os arquivos do disco?",
                $"{ViewModel.ActionsPath} e {ViewModel.LocatorsPath} já existem e não foram abertos aqui. Salvar troca o conteúdo deles pelo destes editores.",
                "Substituir", null);
            if (answer == ContentDialogResult.Primary)
            {
                outcome = await ViewModel.SavePageObjectAsync(overwrite: true);
            }
        }

        return outcome;
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveFile is { } doc)
        {
            await ViewModel.ReloadAsync(doc);
        }
    }

    private async void Overwrite_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveFile is { } doc)
        {
            await ViewModel.SaveFileAsync(doc, overwrite: true);
        }
    }

    // ---- Estrutura, copiar e limpar ----

    private async void Structure_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.LoadStepsAsync();
        StructureDialog.XamlRoot = XamlRoot;
        await StructureDialog.ShowAsync();
    }

    private void StructureDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true; // copia e continua aberto
        Copy(ViewModel.StructureSummary());
    }

    private void CopyActions_Click(object sender, RoutedEventArgs e) => Copy(ViewModel.PageObjects.ActionsCode);

    private void CopyLocators_Click(object sender, RoutedEventArgs e) => Copy(ViewModel.PageObjects.LocatorsCode);

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var answer = await Ask(
            "Limpar passos e código?", "Os passos gravados e o texto dos dois editores somem. Os arquivos já salvos no disco ficam.", "Limpar", null);
        if (answer == ContentDialogResult.Primary)
        {
            await ViewModel.ClearCommand.ExecuteAsync(null);
        }
    }

    private static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private Task<ContentDialogResult> Ask(string title, string message, string primary, string? secondary)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            SecondaryButtonText = secondary ?? string.Empty,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        return dialog.ShowAsync().AsTask();
    }
}
