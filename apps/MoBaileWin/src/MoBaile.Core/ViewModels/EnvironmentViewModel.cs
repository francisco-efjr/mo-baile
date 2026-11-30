using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Tela Ambiente: o que está instalado (<c>setup.check</c>). No Windows o grupo
/// iOS não aparece, e a instalação sugerida é a do
/// <c>tools/setup/instalar-windows.ps1</c>, que vai junto no pacote.
/// </summary>
public sealed class EnvironmentViewModel : PageViewModel
{
    private SetupCheck? _check;

    public EnvironmentViewModel(EngineSession session)
        : base(session)
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
    }

    public IAsyncRelayCommand RefreshCommand { get; }

    public ObservableCollection<SetupGroup> Groups { get; } = [];

    public SetupCheck? Check
    {
        get => _check;
        private set
        {
            if (SetProperty(ref _check, value))
            {
                OnPropertyChanged(nameof(NextStepLine));
                OnPropertyChanged(nameof(InstallCommand));
            }
        }
    }

    public string NextStepLine => Check?.NextStep is { } step
        ? $"Próximo passo: {step.Label}. {step.Detail}"
        : Check is null ? "Conferindo o ambiente…" : "Tudo o que é obrigatório está instalado.";

    /// <summary>Comando para o PowerShell, ou nulo quando não há o que instalar por script.</summary>
    public string? InstallCommand => Check?.NextStep?.Install is { Length: > 0 } target
        ? $"powershell -ExecutionPolicy Bypass -File \"{InstallerScriptPath}\" {target}"
        : null;

    /// <summary>O script ao lado do app (pacote) ou no repositório (desenvolvimento).</summary>
    public string InstallerScriptPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "tools", "setup", "instalar-windows.ps1");

    public Task RefreshAsync() => GuardAsync(async () =>
    {
        var check = await Session.CallAsync<SetupCheck>("setup.check").ConfigureAwait(true);
        HomeViewModel.Replace(Groups, check.Groups.Where(g => g.Id != "ios"));
        Check = check;
    });
}
