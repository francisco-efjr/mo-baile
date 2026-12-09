namespace MoBaile.Core.ViewModels;

/// <summary>
/// Quem prende uma janela de outro processo dentro da tela (no app, o scrcpy
/// como janela filha da janela principal). Fica atrás de uma interface para o
/// view model ser testado sem Win32.
/// </summary>
public interface IEmbeddedWindowHost
{
    /// <summary>Acha a janela pelo título e pelo processo, em até <paramref name="timeout"/>, e a prende na área da tela.</summary>
    Task<bool> AttachAsync(string windowTitle, int processId, TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>
    /// Acha a janela visível de topo do processo com <paramref name="preferredTitle"/> (ou, sem ela, a maior,
    /// como a do receptor AirPlay), em até <paramref name="timeout"/>, e a prende na área da tela.
    /// </summary>
    Task<bool> AttachToProcessAsync(int processId, string? preferredTitle, TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>Solta a referência (a janela fecha com o processo).</summary>
    void Detach();

    /// <summary>Mostra ou esconde a janela presa (página fora de vista, janela minimizada).</summary>
    void SetVisible(bool visible);
}
