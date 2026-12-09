using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Services;
using MoBaile.Core.Dto;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

/// <summary>
/// Relatório: auditoria, inspector do card (clicar num resultado), editor da spec inteira
/// exportação do checklist e importação de prints (o OCR é o do Windows, aqui no app,
/// e o texto vai ao report.import em ocr_lines).
/// </summary>
public sealed partial class ReportPage : Page
{
    private static readonly string[] Filters = ["todos", "ok", "error", "missing"];

    public ReportPage()
    {
        InitializeComponent();
    }

    public ReportViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Report;
        UseSessionBox.IsChecked = ViewModel.UseSession;
        ViewModel.Inspector.PropertyChanged += Inspector_PropertyChanged;
        UpdateInspectorPane();
        ViewModel.Import.Ocr ??= new WindowsOcrService();
        ImportPlatformBox.SelectedIndex = ViewModel.Import.Platform == "ios" ? 1 : 0;
        OcrLanguageText.Text = ViewModel.Import.Ocr.LanguageName is { } language ? $"OCR em {language}" : string.Empty;
        base.OnNavigatedTo(e);
    }

    public static string OrDash(string? text) => string.IsNullOrEmpty(text) ? "Nenhuma pasta escolhida." : text;

    private void GoToImport_Click(object sender, RoutedEventArgs e) => Tabs.SelectedIndex = 2;

    private void GoToEditor_Click(object sender, RoutedEventArgs e) => Tabs.SelectedIndex = 1;

    private async void PickPrints_Click(object sender, RoutedEventArgs e)
    {
        if (await WindowsOcrService.PickFolderAsync() is { } folder)
        {
            ViewModel.Import.PrintsDir = folder;
        }
    }

    private void ImportPlatform_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.Import.Platform = ImportPlatformBox.SelectedIndex == 1 ? "ios" : "android";

    private void OpenReview_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.Import.Result?.ReviewPath);

    private void OpenImportChecklist_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.Import.Result?.ChecklistPath);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.Inspector.PropertyChanged -= Inspector_PropertyChanged;
        base.OnNavigatedFrom(e);
    }

    public static string StatusLabel(string status) => status switch
    {
        "ok" => "Conforme",
        "error" => "Divergente",
        "missing" => "Não disparado",
        _ => status,
    };

    public static Brush? StatusBrush(string status)
    {
        var key = status switch
        {
            "ok" => "MbSuccessBrush",
            "error" => "MbDangerBrush",
            _ => "MbWarningBrush",
        };
        return Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : null;
    }

    public static Visibility ShowIf(string? text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    public static bool HasText(string? text) => !string.IsNullOrEmpty(text);

    private async void OpenSpec_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Editor.IsDirty && !await ConfirmDiscardAsync())
        {
            return;
        }

        var path = await Pickers.OpenFileAsync(".json");
        if (path is not null)
        {
            await ViewModel.OpenSpecAsync(path);
        }
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Descartar as mudanças da spec?",
            Content = new TextBlock { Text = ViewModel.Editor.DirtyLine + " Abrir outra spec perde essas mudanças.", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Descartar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var path = await Pickers.OpenFileAsync(".txt", ".log", ".json", ".tsv");
        if (path is not null)
        {
            ViewModel.UseLog(path);
        }
    }

    private void UseSession_Changed(object sender, RoutedEventArgs e) => ViewModel.UseSession = UseSessionBox.IsChecked == true;

    private void OpenHtml_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.HtmlPath);

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.Export?.Directory);

    private void OpenChecklist_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.Checklist?.Path);

    private void OpenPrint_Click(object sender, RoutedEventArgs e) => Shell.Open(ViewModel.Editor.SelectedPrintPath);

    private void StatusFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not null && StatusFilter.SelectedIndex >= 0)
        {
            ViewModel.StatusFilter = Filters[StatusFilter.SelectedIndex];
        }
    }

    private void CardSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ViewModel.Editor.Search = sender.Text;

    // ---- Inspector ----

    private async void Result_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AuditResult result && ViewModel.SpecPath is { } spec)
        {
            await ViewModel.Inspector.OpenAsync(spec, result.CardIndex);
        }
    }

    private void CloseInspector_Click(object sender, RoutedEventArgs e) => ViewModel.Inspector.Close();

    private void Inspector_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReportCardInspectorViewModel.IsOpen))
        {
            UpdateInspectorPane();
        }
    }

    private void UpdateInspectorPane()
    {
        var open = ViewModel.Inspector.IsOpen;
        InspectorColumn.Width = open ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        MoBaile.App.Controls.Motion.Reveal(InspectorPane, open);
    }
}
