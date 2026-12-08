using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Tela Ambiente: o que está instalado (<c>setup.check</c>). No Windows o grupo
/// iOS aparece sem o que é só do Mac, e a instalação sugerida é a do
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
    public string? InstallCommand => InstallCommandFor(Check?.NextStep?.Install);

    /// <summary>O script ao lado do app (pacote) ou no repositório (desenvolvimento).</summary>
    public string InstallerScriptPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "tools", "setup", "instalar-windows.ps1");

    public Task RefreshAsync() => GuardAsync(async () =>
    {
        var check = await Session.CallAsync<SetupCheck>("setup.check").ConfigureAwait(true);
        HomeViewModel.Replace(Groups, ForWindows(check.Groups));
        Check = check;
    });

    /// <summary>
    /// Os grupos como o Windows mostra: o iOS fica (iPhone por cabo, ADR 0010),
    /// sem os itens que só existem no Mac (Xcode e simulador). Grupo que fica
    /// vazio some.
    /// </summary>
    public static IEnumerable<SetupGroup> ForWindows(IEnumerable<SetupGroup> groups) => groups
        .Select(g => g with { Components = g.Components.Where(c => !HomeViewModel.MacOnlyComponents.Contains(c.Id)).ToList() })
        .Where(g => g.Components.Count > 0);

    /// <summary>
    /// Comando do <c>instalar-windows.ps1</c> para qualquer chave de instalação
    /// do motor (<c>apple-mobile-device</c>, <c>ios-device</c>, <c>android</c>…),
    /// ou nulo quando o item não se instala por script.
    /// </summary>
    public string? InstallCommandFor(string? installKey) => string.IsNullOrWhiteSpace(installKey)
        ? null
        : $"powershell -ExecutionPolicy Bypass -File \"{InstallerScriptPath}\" {installKey}";
}
