using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Services;
using MoBaile.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace MoBaile.App.Pages;

public sealed partial class AnalyticsPage : Page
{
    private bool _syncing;

    public AnalyticsPage()
    {
        InitializeComponent();
    }

    public AnalyticsViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Analytics;
        ViewModel.Sources.CollectionChanged += Sources_CollectionChanged;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        base.OnNavigatedTo(e);
        SyncSource();
        // Com um iPhone na sessão, a lista de iPhones por cabo já vem pronta.
        _ = ViewModel.RefreshSourcesAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.Sources.CollectionChanged -= Sources_CollectionChanged;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        base.OnNavigatedFrom(e);
    }

    public static IReadOnlyList<ParamItem> SelectedParameters(AnalyticsRow? row) => row?.Parameters ?? [];

    public static bool Not(bool value) => !value;

    public static double EnabledOpacity(bool enabled) => enabled ? 1 : 0.5;

    private void Sources_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncSource();

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AnalyticsViewModel.SourceValue))
        {
            SyncSource();
        }
    }

    private void SyncSource()
    {
        _syncing = true;
        SourceBox.SelectedItem = ViewModel.Sources.FirstOrDefault(s => s.Value == ViewModel.SourceValue);
        _syncing = false;
    }

    private void SourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || SourceBox.SelectedItem is not AnalyticsSourceOption option)
        {
            return;
        }

        // iPhone indisponível (bloqueado, sem confiança) não pode ser escolhido: volta ao que estava.
        if (!option.Enabled)
        {
            SyncSource();
            return;
        }

        ViewModel.SourceValue = option.Value;
    }

    private void CopyTsv_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Count == 0)
        {
            CopyStatus.Text = "Nada para copiar ainda.";
            return;
        }

        var package = new DataPackage();
        package.SetText(ViewModel.BuildTsv());
        Clipboard.SetContent(package);
        CopyStatus.Text = $"{ViewModel.Count} eventos copiados em TSV.";
    }

    private async void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        var json = await ViewModel.BuildExportJsonAsync();
        if (json is null)
        {
            return;
        }

        var picker = new FileSavePicker { SuggestedFileName = "log_obtido", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("JSON", [".json"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Pickers.WindowHandle);
        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        await File.WriteAllTextAsync(file.Path, json);
        CopyStatus.Text = $"Salvo em {file.Name}.";
    }
}
