using CommunityToolkit.Mvvm.Input;
using MoBaile.Core.Dto;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Assistente "Montar o guia com o meu iPhone": para cada passo, o dono deixa a
/// tela certa aberta no iPhone (por cabo), clica em Capturar
/// (<c>ios_screen.snapshot</c>, 5 a 20 s pelo túnel) e marca onde tocaria.
/// No fim, as capturas e os pontos vão para o <see cref="AirPlayGuideStore"/>.
/// </summary>
public sealed class GuideWizardViewModel : PageViewModel
{
    private readonly AirPlayGuideStore _store;
    private readonly GuideCapture?[] _captures = new GuideCapture?[AirPlayGuide.Steps.Count];
    private int _index;

    public GuideWizardViewModel(EngineSession session, AirPlayGuideStore store, string? iphoneId = null)
        : base(session)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        IphoneId = iphoneId;
        CaptureCommand = new AsyncRelayCommand(CaptureAsync, () => !IsBusy);
        RedoCommand = new RelayCommand(Redo, () => Current is not null && !IsBusy);
        NextCommand = new RelayCommand(Next, () => CanGoNext);
        BackCommand = new RelayCommand(Back, () => Index > 0 && !IsBusy);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsBusy))
            {
                NotifyCommands();
            }
        };
    }

    /// <summary>O iPhone por cabo que vai ser capturado (vira o aparelho da sessão antes da captura).</summary>
    public string? IphoneId { get; }

    public IAsyncRelayCommand CaptureCommand { get; }

    public IRelayCommand RedoCommand { get; }

    /// <summary>Próximo passo; no último, salva o guia.</summary>
    public IRelayCommand NextCommand { get; }

    public IRelayCommand BackCommand { get; }

    /// <summary>Guia salvo no fim (nulo até lá).</summary>
    public AirPlayGuide? Saved { get; private set; }

    public event Action<AirPlayGuide>? Completed;

    public int Index
    {
        get => _index;
        private set
        {
            if (SetProperty(ref _index, value))
            {
                OnStepChanged();
            }
        }
    }

    public AirPlayGuideStepInfo Step => AirPlayGuide.Steps[Index];

    public string StepHeader => $"Passo {Index + 1} de {AirPlayGuide.Steps.Count}";

    public bool IsLastStep => Index == AirPlayGuide.Steps.Count - 1;

    public string NextLabel => IsLastStep ? "Salvar o guia" : "Próximo";

    public GuideCapture? Current => _captures[Index];

    public bool HasCapture => Current is not null;

    public bool HasPoint => Current?.Point is not null;

    public string Hint => Current switch
    {
        null => IsBusy ? "Capturando a tela do iPhone… pode levar até 20 s." : "Deixe a tela pedida aberta no iPhone e clique em Capturar.",
        { Point: null } => $"Clique na imagem onde você tocaria: {Step.Tap.ToLowerInvariant()}.",
        _ => IsLastStep ? "Pronto. Clique em Salvar o guia, ou clique de novo para mudar o ponto." : "Pronto. Clique em Próximo, ou clique de novo para mudar o ponto.",
    };

    public bool CanGoNext => HasPoint && !IsBusy;

    /// <summary>Marca o ponto de toque, em pixels da captura.</summary>
    public void SetPoint(double x, double y)
    {
        if (Current is not { } capture)
        {
            return;
        }

        _captures[Index] = capture with { Point = GuidePoint.FromPixels(x, y, capture.Width, capture.Height) };
        OnStepChanged();
    }

    private async Task CaptureAsync()
    {
        await GuardAsync(async () =>
        {
            if (IphoneId is { } id && Session.DeviceId != id)
            {
                await Session.SelectDeviceAsync("ios", id).ConfigureAwait(true);
            }

            OnStepChanged(); // mostra "capturando"
            var shot = await Session.CallAsync<IosSnapshot>("ios_screen.snapshot").ConfigureAwait(true);
            byte[] png;
            try
            {
                png = Convert.FromBase64String(shot.ImageBase64);
            }
            catch (FormatException exc)
            {
                throw new EngineException(EngineFailure.Protocol, "A captura do iPhone veio estragada. Tente de novo.", inner: exc);
            }

            if (png.Length == 0 || shot.Width <= 0 || shot.Height <= 0)
            {
                throw new EngineException(EngineFailure.Protocol, "A captura do iPhone veio vazia. Tente de novo.");
            }

            _captures[Index] = new GuideCapture(png, shot.Width, shot.Height);
        }).ConfigureAwait(true);
        OnStepChanged();
    }

    private void Redo()
    {
        _captures[Index] = null;
        OnStepChanged();
    }

    private void Next()
    {
        if (!HasPoint)
        {
            return;
        }

        if (!IsLastStep)
        {
            Index++;
            return;
        }

        try
        {
            Saved = _store.Save(_captures!, DateTimeOffset.Now);
            OnPropertyChanged(nameof(Saved));
            Completed?.Invoke(Saved);
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
        {
            Error = $"Não consegui salvar o guia em {_store.Directory}: {exc.Message}";
        }
    }

    private void Back()
    {
        if (Index > 0)
        {
            Index--;
        }
    }

    private void OnStepChanged()
    {
        OnPropertyChanged(nameof(Step));
        OnPropertyChanged(nameof(StepHeader));
        OnPropertyChanged(nameof(IsLastStep));
        OnPropertyChanged(nameof(NextLabel));
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(HasCapture));
        OnPropertyChanged(nameof(HasPoint));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(CanGoNext));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        CaptureCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(CanGoNext));
    }
}
