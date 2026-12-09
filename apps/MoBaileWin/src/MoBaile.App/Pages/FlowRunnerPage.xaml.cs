using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using MoBaile.App.Controls;
using MoBaile.App.Services;
using MoBaile.Core.ViewModels;

namespace MoBaile.App.Pages;

/// <summary>
/// Execução de fluxos (as sheets "Executar fluxo" e "Estrutura do fluxo" do
/// Mac numa tela só): passos, andamento, console, Maestro.
/// </summary>
public sealed partial class FlowRunnerPage : Page
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private Storyboard? _progressStory;

    public FlowRunnerPage()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => ViewModel?.Tick();
    }

    public FlowRunnerViewModel ViewModel { get; private set; } = null!;

    public static string IosNote => FlowRunnerViewModel.IosNote;

    public static bool Not(bool value) => !value;

    public static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility HideWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = ExtraViewModels.Flows;
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Log.CollectionChanged += OnLogChanged;
        RunProgress.Value = ViewModel.ProgressPercent;
        _clock.Start();
        _ = ViewModel.EnsureLoadedAsync();
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _clock.Stop();
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.Log.CollectionChanged -= OnLogChanged;
        base.OnNavigatedFrom(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FlowRunnerViewModel.ProgressPercent))
        {
            return;
        }

        // A barra desliza até o passo novo; voltar a zero (nova execução) e sem animação, salta.
        var alvo = ViewModel.ProgressPercent;
        var anterior = RunProgress.Value;
        _progressStory?.Stop();
        RunProgress.Value = alvo;
        if (Motion.Enabled && alvo > anterior)
        {
            var anim = Motion.To(RunProgress, "Value", alvo, 360, Motion.EaseOut, from: anterior);
            anim.EnableDependentAnimation = true;
            _progressStory = new Storyboard { FillBehavior = FillBehavior.Stop };
            _progressStory.Children.Add(anim);
            _progressStory.Begin();
        }

        // O passo em execução fica à vista.
        if (ViewModel.Steps.FirstOrDefault(s => s.State == FlowStepState.Running) is { } atual)
        {
            StepList.ScrollIntoView(atual);
        }
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && ViewModel.Log.Count > 0)
        {
            LogList.ScrollIntoView(ViewModel.Log[^1]);
        }
    }

    private void StepList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is FlowStepRow row)
        {
            AutomationProperties.SetName(args.ItemContainer, row.AccessibleName);
            row.PropertyChanged -= Row_PropertyChanged;
            row.PropertyChanged += Row_PropertyChanged;
        }
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is FlowStepRow row && e.PropertyName == nameof(FlowStepRow.AccessibleName)
            && StepList.ContainerFromItem(row) is DependencyObject container)
        {
            AutomationProperties.SetName(container, row.AccessibleName);
        }
    }

    // ---------------------------------------------------------------- cores e ícones

    private static Brush? Resource(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : null;

    public static string StateGlyph(FlowStepState state) => state switch
    {
        FlowStepState.Passed => "",
        FlowStepState.Failed => "",
        FlowStepState.Running => "",
        _ => "",
    };

    public static Brush? StateBrush(FlowStepState state) => state switch
    {
        FlowStepState.Passed => Resource("MbSuccessBrush"),
        FlowStepState.Failed => Resource("MbDangerBrush"),
        FlowStepState.Running => Resource("MbAccentTextBrush"),
        _ => Resource("TextFillColorTertiaryBrush"),
    };

    public static Brush? RowBackground(FlowStepState state) =>
        state == FlowStepState.Running ? Resource("SubtleFillColorSecondaryBrush") : null;

    public static Brush? BadgeBrush(FlowRunState state) => state switch
    {
        FlowRunState.Running => Resource("AccentFillColorDefaultBrush"),
        FlowRunState.Passed => Resource("SystemFillColorSuccessBrush"),
        FlowRunState.Failed => Resource("SystemFillColorCriticalBrush"),
        _ => Resource("ControlStrongFillColorDefaultBrush"),
    };

    public static Brush? ProgressBrush(FlowRunState state) => state switch
    {
        FlowRunState.Passed => Resource("MbSuccessBrush"),
        FlowRunState.Failed => Resource("MbDangerBrush"),
        _ => Resource("AccentFillColorDefaultBrush"),
    };

    public static InfoBarSeverity NoticeSeverity(FlowRunState state) => state switch
    {
        FlowRunState.Passed => InfoBarSeverity.Success,
        FlowRunState.Failed => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Informational,
    };

    public static Brush? PrefixBrush(string prefix) => prefix switch
    {
        "PASS" => Resource("MbSuccessBrush"),
        "FAIL" => Resource("MbDangerBrush"),
        "STOP" => Resource("MbWarningBrush"),
        _ => Resource("MbInfoBrush"),
    };

    // ---------------------------------------------------------------- ações

    private async void RunMaestro_Click(object sender, RoutedEventArgs e)
    {
        var path = await Pickers.OpenFileAsync(".yaml", ".yml");
        if (path is not null && ViewModel.CanRunMaestro)
        {
            await ViewModel.RunMaestroAsync(path);
        }
    }

    private void CopySummary_Click(object sender, RoutedEventArgs e) => DesktopIo.Copy(ViewModel.CopySummary());

    private void CopyLog_Click(object sender, RoutedEventArgs e) => DesktopIo.Copy(ViewModel.LogText());

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Shell.Open(Path.GetDirectoryName(ViewModel.ExportedPath));
}
