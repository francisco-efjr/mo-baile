using MoBaile.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace MoBaile.App.Services;

/// <summary>
/// View models da Rede HTTP, da Execução de fluxos e da Execução do projeto, vivos enquanto o app
/// estiver aberto (como os do <see cref="AppViewModels"/>), presos à sessão única.
/// </summary>
internal static class ExtraViewModels
{
    private static HttpNetworkViewModel? _network;
    private static FlowRunnerViewModel? _flows;
    private static ExecutionViewModel? _execution;

    public static HttpNetworkViewModel Network => _network ??= new HttpNetworkViewModel(App.Session);

    public static FlowRunnerViewModel Flows => _flows ??= CreateFlows();

    public static ExecutionViewModel Execution => _execution ??= CreateExecution();

    // As escolhas da barra de cada tela valem para a próxima vez (Ajustes guardam).
    private static FlowRunnerViewModel CreateFlows()
    {
        var vm = new FlowRunnerViewModel(App.Session) { LaunchApp = AppExtras.Settings.FlowLaunchApp };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FlowRunnerViewModel.LaunchApp))
            {
                AppExtras.Settings.FlowLaunchApp = vm.LaunchApp;
            }
        };
        AppExtras.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MoBaile.Core.ViewModels.AppSettings.FlowLaunchApp))
            {
                vm.LaunchApp = AppExtras.Settings.FlowLaunchApp;
            }
        };
        return vm;
    }

    private static ExecutionViewModel CreateExecution()
    {
        var vm = new ExecutionViewModel(App.Session) { RecordVideo = AppExtras.Settings.RecordVideo };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExecutionViewModel.RecordVideo))
            {
                AppExtras.Settings.RecordVideo = vm.RecordVideo;
            }
        };
        AppExtras.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MoBaile.Core.ViewModels.AppSettings.RecordVideo))
            {
                vm.RecordVideo = AppExtras.Settings.RecordVideo;
            }
        };
        return vm;
    }
}

/// <summary>Área de transferência e "Salvar como" das telas novas.</summary>
internal static class DesktopIo
{
    public static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    public static async Task<string?> SaveFileAsync(string suggestedName, string typeLabel, string extension)
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
        picker.FileTypeChoices.Add(typeLabel, [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Pickers.WindowHandle);
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    /// <summary>Escolhe uma pasta (o projeto da aba Execução).</summary>
    public static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Pickers.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
