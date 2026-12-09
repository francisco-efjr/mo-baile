using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Controls;
using MoBaile.App.Services;
using MoBaile.Core.Dto;
using MoBaile.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace MoBaile.App.Pages;

/// <summary>
/// Logs do aparelho. A lista é um ItemsRepeater virtualizado (só as linhas visíveis
/// existem); os lotes chegam já juntados pelo view model. Sair da página não para a
/// captura: o view model vive no app e esta página só se inscreve enquanto aparece.
/// </summary>
public sealed partial class DeviceLogPage : Page
{
    /// <summary>Distância do fim (px) que ainda conta como "no fim".</summary>
    private const double BottomSlack = 48;

    private bool _autoScrolling;
    private FrameworkElement? _selectedRow;

    public DeviceLogPage()
    {
        InitializeComponent();
    }

    public DeviceLogViewModel ViewModel { get; private set; } = null!;

    public static string NotConvertedNote => DeviceLogViewModel.NotConvertedNote;

    private sealed record LevelOption(string Value, string Label);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).DeviceLog;
        base.OnNavigatedTo(e);
        var options = DevLogLevels.All.Select(l => new LevelOption(l, l == "debug" ? "Todos os níveis" : $"{DevLogLevels.Label(l)} ou mais")).ToList();
        LevelBox.ItemsSource = options;
        LevelBox.SelectedItem = options.FirstOrDefault(o => o.Value == ViewModel.MinLevel) ?? options[0];
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.EntriesAppended += ViewModel_EntriesAppended;
        ViewModel.Entries.CollectionChanged += Entries_CollectionChanged;
        SelectTab(ViewModel.Tab);
        UpdateEmpty();
        UpdatePill(animate: false);
        UpdateDetails(animate: false);
        if (ViewModel.IsFollowing)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ScrollToEnd);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.EntriesAppended -= ViewModel_EntriesAppended;
        ViewModel.Entries.CollectionChanged -= Entries_CollectionChanged;
        base.OnNavigatedFrom(e);
    }

    // ---- Ajudantes do x:Bind ----

    public static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility HideWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowIf(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    public static double ToDouble(int value) => value;

    public void SetCollectMinutes(double value)
    {
        if (!double.IsNaN(value))
        {
            ViewModel.CollectMinutes = (int)Math.Round(value);
        }
    }

    public static string SubsystemHint(bool ios) => ios ? "Subsistema (prefixo)" : "Tag (prefixo)";

    public static string OriginHeader(bool ios) => ios ? "Subsistema · categoria" : "Tag";

    public static string EmptyText(bool running, bool hasDevice) => !hasDevice
        ? "Escolha um aparelho no Início para ver os logs dele."
        : running
            ? "Esperando registros que passem no filtro…"
            : "Clique em Iniciar para acompanhar os logs do aparelho, ou abra um arquivo .jsonl.";

    public static string PreviewHeader(bool truncated) => truncated ? "Conteúdo (cortado em 512 KB; baixe para ver inteiro)" : "Conteúdo";

    public static string PreviewText(string? text) => text ?? "Escolha um relatório à esquerda para ver o conteúdo.";

    public static string CrashLine(CrashReport report) =>
        string.Join(" · ", new[] { report.Process, FormatDate(report.Modified), report.SizeLabel }.Where(s => !string.IsNullOrEmpty(s)));

    private static string? FormatDate(string? iso) =>
        DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var when)
            ? when.LocalDateTime.ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))
            : iso;

    public static string RowName(DevLogEntry entry) => $"{entry.LevelLabel}, {entry.ShortTime}, {entry.ProcessLabel}: {entry.SingleLine}";

    /// <summary>Cores de estado do tema (as mesmas do resto do app).</summary>
    public static Brush LevelBrush(string level) => Resource(level switch
    {
        "fault" or "error" => "MbDangerBrush",
        "warning" => "MbWarningBrush",
        "notice" or "info" => "MbInfoBrush",
        _ => "TextFillColorSecondaryBrush",
    });

    public static Brush DotBrush(bool running) => Resource(running ? "MbSuccessBrush" : "TextFillColorDisabledBrush");

    private static Brush Resource(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : new SolidColorBrush(Microsoft.UI.Colors.Gray);

    // ---- Estado do view model ----

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DeviceLogViewModel.HasNewPill):
            case nameof(DeviceLogViewModel.IsFollowing):
                UpdatePill(animate: true);
                break;
            case nameof(DeviceLogViewModel.Selected):
                UpdateDetails(animate: true);
                HighlightSelected();
                break;
            case nameof(DeviceLogViewModel.Tab):
                SelectTab(ViewModel.Tab);
                break;
            case nameof(DeviceLogViewModel.IsRunning):
            case nameof(DeviceLogViewModel.HasDevice):
                UpdateEmpty();
                break;
        }
    }

    private void Entries_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void UpdateEmpty() => EmptyLog.Visibility = ViewModel.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void UpdatePill(bool animate)
    {
        var show = ViewModel.HasNewPill;
        if (animate)
        {
            Motion.Reveal(NewPill, show, offsetY: 12);
        }
        else
        {
            NewPill.Visibility = ShowWhen(show);
        }
    }

    private void UpdateDetails(bool animate)
    {
        var show = ViewModel.HasSelection;
        if (animate && (DetailsPane.Visibility == Visibility.Visible) != show)
        {
            Motion.Reveal(DetailsPane, show, offsetY: 0);
        }
        else
        {
            DetailsPane.Visibility = ShowWhen(show);
        }
    }

    // ---- Seguir o fim ----

    private void ViewModel_EntriesAppended(int count)
    {
        if (ViewModel.IsFollowing)
        {
            // Depois do layout, para a altura nova já valer.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ScrollToEnd);
        }
    }

    private void ScrollToEnd()
    {
        LogScroll.UpdateLayout();
        if (LogScroll.VerticalOffset >= LogScroll.ScrollableHeight - 0.5)
        {
            return;
        }

        _autoScrolling = true;
        LogScroll.ChangeView(null, LogScroll.ScrollableHeight, null, disableAnimation: true);
    }

    private void LogScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (e.IsIntermediate)
        {
            return;
        }

        var atBottom = LogScroll.VerticalOffset >= LogScroll.ScrollableHeight - BottomSlack;
        if (_autoScrolling)
        {
            _autoScrolling = false;
            return;
        }

        if (!atBottom && ViewModel.IsFollowing)
        {
            ViewModel.UserScrolledAway();
        }
        else if (atBottom && !ViewModel.IsFollowing)
        {
            ViewModel.ResumeFollowing();
        }
    }

    private void Follow_Click(object sender, RoutedEventArgs e)
    {
        if (FollowToggle.IsChecked == true)
        {
            ViewModel.ResumeFollowing();
            ScrollToEnd();
        }
        else
        {
            ViewModel.UserScrolledAway();
        }
    }

    private void NewPill_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ResumeFollowing();
        _autoScrolling = true;
        LogScroll.ChangeView(null, LogScroll.ScrollableHeight, null, disableAnimation: !Motion.Enabled);
    }

    // ---- Linhas e seleção ----

    private void LogRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Panel row)
        {
            var selected = ReferenceEquals(row.DataContext, ViewModel.Selected);
            row.Background = selected ? Resource("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (selected)
            {
                _selectedRow = row;
            }
        }
    }

    private void HighlightSelected()
    {
        if (_selectedRow is Panel old)
        {
            old.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            _selectedRow = null;
        }

        if (ViewModel.Selected is { } entry && IndexOf(entry) is var index and >= 0
            && LogRepeater.TryGetElement(index) is Panel row)
        {
            row.Background = Resource("SubtleFillColorSecondaryBrush");
            _selectedRow = row;
        }
    }

    private int IndexOf(DevLogEntry entry)
    {
        var entries = ViewModel.Entries;
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(entries[i], entry))
            {
                return i;
            }
        }

        return -1;
    }

    private void Row_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DevLogEntry entry })
        {
            ViewModel.Selected = entry;
            LogScroll.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Setas, Home e End andam pela lista; Esc fecha os detalhes.</summary>
    private void LogScroll_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var entries = ViewModel.Entries;
        if (entries.Count == 0)
        {
            return;
        }

        var current = ViewModel.Selected is { } s ? IndexOf(s) : -1;
        int? next = e.Key switch
        {
            VirtualKey.Down => Math.Min(current + 1, entries.Count - 1),
            VirtualKey.Up => current < 0 ? entries.Count - 1 : Math.Max(current - 1, 0),
            VirtualKey.Home => 0,
            VirtualKey.End => entries.Count - 1,
            VirtualKey.PageDown => Math.Min(current + 20, entries.Count - 1),
            VirtualKey.PageUp => Math.Max(current - 20, 0),
            _ => null,
        };
        if (e.Key == VirtualKey.Escape && ViewModel.HasSelection)
        {
            ViewModel.Selected = null;
            e.Handled = true;
            return;
        }

        if (next is not { } index)
        {
            return;
        }

        e.Handled = true;
        ViewModel.Selected = entries[index];
        LogRepeater.GetOrCreateElement(index).StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs e) => ViewModel.Selected = null;

    private void CopyDetails_Click(object sender, RoutedEventArgs e) => Copy(ViewModel.SelectedDetails);

    private void CopySelection_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is { } entry)
        {
            Copy(DeviceLogViewModel.FormatLine(entry));
        }
    }

    private static void Copy(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    // ---- Filtro, atalhos e arquivo ----

    private void LevelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LevelBox.SelectedItem is LevelOption option && ViewModel is not null)
        {
            ViewModel.MinLevel = option.Value;
        }
    }

    private void FocusFilter_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (ViewModel.Tab != DeviceLogTab.Live)
        {
            ViewModel.Tab = DeviceLogTab.Live;
        }

        TextFilterBox.Focus(FocusState.Keyboard);
        TextFilterBox.SelectAll();
    }

    private async void Save_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ViewModel.SaveAsync("log");
    }

    private async void SaveLog_Click(object sender, RoutedEventArgs e) => await ViewModel.SaveAsync("log");

    private async void SaveJsonl_Click(object sender, RoutedEventArgs e) => await ViewModel.SaveAsync("jsonl");

    private void SavedBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.DismissSaved();

    private void OpenSavedFolder_Click(object sender, RoutedEventArgs e) => OpenFolderOf(ViewModel.SavedPath);

    private async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (await Pickers.OpenFileAsync(".jsonl") is { } path)
        {
            await ViewModel.LoadFileAsync(path);
        }
    }

    private static void OpenFolderOf(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        // Pasta .logarchive é diretório: abre a pasta que a contém.
        Shell.Open(System.IO.Path.GetDirectoryName(path.TrimEnd('\\', '/')) ?? path);
    }

    // ---- Abas ----

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (ViewModel is null)
        {
            return;
        }

        ViewModel.Tab = (sender.SelectedItem?.Tag as string) switch
        {
            "crashes" => DeviceLogTab.Crashes,
            "collect" => DeviceLogTab.Collect,
            _ => DeviceLogTab.Live,
        };
    }

    private void SelectTab(DeviceLogTab tab)
    {
        var tag = tab switch
        {
            DeviceLogTab.Crashes => "crashes",
            DeviceLogTab.Collect => "collect",
            _ => "live",
        };
        foreach (var item in Tabs.Items)
        {
            if (item.Tag as string == tag && !item.IsSelected)
            {
                item.IsSelected = true;
            }
        }

        Swap(LivePanel, tab == DeviceLogTab.Live);
        Swap(CrashesPanel, tab == DeviceLogTab.Crashes);
        Swap(CollectPanel, tab == DeviceLogTab.Collect);
    }

    /// <summary>Troca de aba: a nova sobe e aparece (sem animação se o Windows pede menos movimento).</summary>
    private static void Swap(UIElement panel, bool show)
    {
        if (show && panel.Visibility != Visibility.Visible)
        {
            Motion.Reveal(panel, true, offsetY: 8);
        }
        else if (!show)
        {
            panel.Visibility = Visibility.Collapsed;
        }
    }

    // ---- Falhas ----

    private void CrashList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        PullButton.IsEnabled = CrashList.SelectedItems.Count > 0;
        ViewModel.SelectedCrash = CrashList.SelectedItems.Count == 1 ? CrashList.SelectedItem as CrashReport : ViewModel.SelectedCrash;
    }

    private async void Pull_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.PullCrashesAsync(CrashList.SelectedItems.OfType<CrashReport>().ToList());

    private void OpenPulledFolder_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.PulledFolder);

    // ---- Coletar ----

    private void OpenCollectedFolder_Click(object sender, RoutedEventArgs e) => OpenFolderOf(ViewModel.CollectedPath);

    private async void OpenCollected_Click(object sender, RoutedEventArgs e) => await ViewModel.OpenCollectedAsync();
}
