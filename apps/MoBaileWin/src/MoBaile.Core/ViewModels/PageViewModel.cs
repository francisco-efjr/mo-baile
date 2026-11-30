using CommunityToolkit.Mvvm.ComponentModel;
using MoBaile.Core.Engine;

namespace MoBaile.Core.ViewModels;

/// <summary>
/// Base das telas: ocupado, erro em português e a chamada protegida. Erro de
/// motor vira <see cref="Error"/>; cancelamento não é erro e não aparece.
/// </summary>
public abstract class PageViewModel : ObservableObject
{
    private bool _isBusy;
    private string? _error;

    protected PageViewModel(EngineSession session)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public EngineSession Session { get; }

    public bool IsBusy
    {
        get => _isBusy;
        protected set => SetProperty(ref _isBusy, value);
    }

    public string? Error
    {
        get => _error;
        protected set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>Roda <paramref name="work"/> marcando ocupado e guardando o erro. Devolve se deu certo.</summary>
    protected async Task<bool> GuardAsync(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        IsBusy = true;
        Error = null;
        try
        {
            await work().ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (EngineException exc)
        {
            Error = exc.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
