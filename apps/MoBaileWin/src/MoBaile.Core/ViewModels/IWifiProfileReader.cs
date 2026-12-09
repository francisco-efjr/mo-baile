namespace MoBaile.Core.ViewModels;

/// <summary>Como o PC chega à internet agora.</summary>
public enum PcNetworkKind
{
    /// <summary>Sem rede (ou não deu para saber).</summary>
    None,

    /// <summary>Wi-Fi: o iPhone entra na mesma rede.</summary>
    Wifi,

    /// <summary>Cabo: o iPhone entra no Wi-Fi do mesmo roteador.</summary>
    Wired,
}

/// <param name="Kind">Wi-Fi, cabo ou nada.</param>
/// <param name="Ssid">Nome da rede Wi-Fi (só no Wi-Fi).</param>
public sealed record PcNetwork(PcNetworkKind Kind, string? Ssid = null);

/// <summary>Segurança de uma rede Wi-Fi salva no Windows.</summary>
/// <param name="Open">Rede aberta (sem senha): QR com <c>T:nopass</c>.</param>
/// <param name="Key">Senha em claro; nula em rede aberta.</param>
public sealed record WifiSecret(bool Open, string? Key);

/// <summary>
/// Rede do PC e a senha do perfil Wi-Fi salvo, atrás de uma interface para o
/// view model ser testado sem WinRT nem <c>netsh</c>. A senha só vira QR; nunca
/// vai para log.
/// </summary>
public interface IWifiProfileReader
{
    Task<PcNetwork> GetCurrentAsync(CancellationToken cancellationToken = default);

    /// <summary>Senha da rede <paramref name="ssid"/>; nula quando não dá para ler (sem perfil, sem permissão, erro).</summary>
    Task<WifiSecret?> ReadSecretAsync(string ssid, CancellationToken cancellationToken = default);
}
