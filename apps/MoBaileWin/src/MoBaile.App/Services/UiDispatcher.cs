using Microsoft.UI.Dispatching;
using MoBaile.Core.Engine;

namespace MoBaile.App.Services;

/// <summary>Leva o trabalho para a thread da interface do WinUI.</summary>
public sealed class UiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (queue.HasThreadAccess)
        {
            action();
        }
        else
        {
            queue.TryEnqueue(() => action());
        }
    }
}
