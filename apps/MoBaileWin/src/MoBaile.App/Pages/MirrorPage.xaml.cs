using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Controls;
using MoBaile.Core.Dto;
using MoBaile.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace MoBaile.App.Pages;

/// <summary>
/// Desenha o quadro que o view model já decodificou de base64. A troca de
/// imagem espera a anterior terminar de decodificar: chegou outra no meio,
/// só a mais nova é desenhada (sem fila de quadros velhos).
/// </summary>
public sealed partial class MirrorPage : Page
{
    private bool _decoding;
    private MirrorFrame? _next;

    public MirrorPage()
    {
        InitializeComponent();
    }

    public MirrorViewModel ViewModel { get; private set; } = null!;

    public static bool HasText(string? text) => !string.IsNullOrEmpty(text);

    public static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility HideWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static IReadOnlyList<AttributeRow> Rows(IReadOnlyList<KeyValuePair<string, string>> rows) =>
        rows.Select(r => new AttributeRow(r.Key, r.Value)).ToList();

    private sealed record StrategyOption(string Value, string Label);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ((AppViewModels)e.Parameter).Mirror;
        var apps = (AppViewModels)e.Parameter;
        CaptureBar.Attach(apps.Recording, apps.Passive);
        ViewModel.FrameReady += OnFrameReady;
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.PageObjects.PropertyChanged += OnPageObjectsChanged;
        var options = LocatorStrategies.All.Select(s => new StrategyOption(s, LocatorStrategies.Label(s))).ToList();
        StrategyBox.ItemsSource = options;
        StrategyBox.SelectedItem = options.First(o => o.Value == ViewModel.PageObjects.Strategy);
        ShowRecorded(animate: false);
        if (ViewModel.Frame is { } atual)
        {
            OnFrameReady(atual);
        }

        _ = ViewModel.SetVisibleAsync(true);
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.FrameReady -= OnFrameReady;
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.PageObjects.PropertyChanged -= OnPageObjectsChanged;
        // Fora da tela, o stream para: a Tela do aparelho liga o dela, sem disputa.
        _ = ViewModel.OnHiddenAsync();
        base.OnNavigatedFrom(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MirrorViewModel.Selected))
        {
            UpdateHighlight();
        }
    }

    private void OnPageObjectsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PageObjectState.LastRecordedSummary))
        {
            ShowRecorded(animate: true);
        }
    }

    /// <summary>O passo recém-gravado aparece embaixo do botão (sobe e aparece; sem movimento se o Windows pede).</summary>
    private void ShowRecorded(bool animate)
    {
        var summary = ViewModel.PageObjects.LastRecordedSummary;
        RecordedText.Text = summary ?? string.Empty;
        if (animate && summary is not null)
        {
            RecordedNote.Visibility = Visibility.Collapsed;
            Motion.Reveal(RecordedNote, true, offsetY: 8);
        }
        else
        {
            RecordedNote.Visibility = ShowWhen(summary is not null);
        }
    }

    private void StrategyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StrategyBox.SelectedItem is StrategyOption option && ViewModel is not null)
        {
            ViewModel.PageObjects.Strategy = option.Value;
        }
    }

    private void CopyXPath_Click(object sender, RoutedEventArgs e) => Copy(ViewModel.Selected?.XPath());

    private void CopyLocator_Click(object sender, RoutedEventArgs e) => Copy(ViewModel.Selected?.LocatorValue());

    private void CopyAll_Click(object sender, RoutedEventArgs e) => Copy(ViewModel.Selected?.AttributesText());

    private void OpenPageObjects_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("workspace");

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

    private async void OnFrameReady(MirrorFrame frame)
    {
        if (_decoding)
        {
            _next = frame;
            return;
        }

        _decoding = true;
        try
        {
            var current = frame;
            while (current is not null)
            {
                _next = null;
                var bitmap = new BitmapImage();
                using (var stream = new MemoryStream(current.Image, writable: false))
                {
                    await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
                }

                MirrorImage.Source = bitmap;
                EmptyMirror.Visibility = Visibility.Collapsed;
                UpdateHighlight();
                current = _next;
            }
        }
        catch (Exception exc) when (exc is ArgumentException or IOException or System.Runtime.InteropServices.COMException)
        {
            Services.AppLog.Write($"Quadro do espelho não decodificou: {exc.Message}");
        }
        finally
        {
            _decoding = false;
        }
    }

    private async void MirrorBox_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(MirrorBox);
        var (w, h) = (MirrorBox.ActualWidth, MirrorBox.ActualHeight);
        var inspect = InspectToggle.IsChecked == true || point.Properties.IsRightButtonPressed;
        e.Handled = true;
        if (inspect)
        {
            await ViewModel.InspectAsync(point.Position.X, point.Position.Y, w, h);
        }
        else
        {
            await ViewModel.TapAsync(point.Position.X, point.Position.Y, w, h);
        }
    }

    private void MirrorBox_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateHighlight();

    private void UpdateHighlight()
    {
        var rect = ViewModel?.HighlightIn(MirrorBox.ActualWidth, MirrorBox.ActualHeight);
        if (rect is not { } r)
        {
            Highlight.Visibility = Visibility.Collapsed;
            return;
        }

        Canvas.SetLeft(Highlight, r.X);
        Canvas.SetTop(Highlight, r.Y);
        Highlight.Width = r.Width;
        Highlight.Height = r.Height;
        Highlight.Visibility = Visibility.Visible;
    }
}

/// <summary>Uma linha do painel de atributos ("—" quando vazio, e o nome lido pelo Narrador).</summary>
public sealed record AttributeRow(string Key, string Value)
{
    public string Shown => string.IsNullOrEmpty(Value) ? "—" : Value;

    public string Spoken => string.IsNullOrEmpty(Value) ? $"{Key}: vazio" : $"{Key}: {Value}";
}