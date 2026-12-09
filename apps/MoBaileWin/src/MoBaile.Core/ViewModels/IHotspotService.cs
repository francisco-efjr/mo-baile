namespace MoBaile.Core.ViewModels;

/// <summary>Como está o hotspot (Ponto de acesso móvel) do Windows.</summary>
/// <param name="Capable">O PC consegue criar hotspot a partir da conexão de internet atual.</param>
/// <param name="IsOn">O hotspot já está ligado.</param>
/// <param name="Ssid">Nome da rede configurada pelo dono (só leitura: o Mo baile não muda).</param>
/// <param name="Passphrase">Senha configurada pelo dono.</param>
public sealed record HotspotInfo(bool Capable, bool IsOn, string? Ssid, string? Passphrase);

/// <summary>
/// Hotspot do Windows, atrás de uma interface para o view model ser testado sem
/// WinRT. O app usa o <c>NetworkOperatorTetheringManager</c> do perfil de
/// internet. Nunca altera a configuração (nome e senha) do dono.
/// </summary>
public interface IHotspotService
{
    Task<HotspotInfo> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Liga o hotspot com a configuração que já existe. Erro vira exceção com texto em português.</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}
