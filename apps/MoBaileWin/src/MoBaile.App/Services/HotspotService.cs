using MoBaile.Core.ViewModels;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace MoBaile.App.Services;

/// <summary>
/// Hotspot (Ponto de acesso móvel) do Windows pelo
/// <see cref="NetworkOperatorTetheringManager"/> do perfil de internet atual.
/// Só lê o nome e a senha que o dono configurou; nunca chama
/// <c>ConfigureAccessPointAsync</c>.
/// </summary>
internal sealed class HotspotService : IHotspotService
{
    public Task<HotspotInfo> GetAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (Manager() is not { } manager)
            {
                return Task.FromResult(new HotspotInfo(false, false, null, null));
            }

            var config = manager.GetCurrentAccessPointConfiguration();
            var on = manager.TetheringOperationalState == TetheringOperationalState.On;
            return Task.FromResult(new HotspotInfo(true, on, config.Ssid, config.Passphrase));
        }
        catch (Exception exc) when (exc is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Write($"Hotspot indisponível: {exc.Message}");
            return Task.FromResult(new HotspotInfo(false, false, null, null));
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var manager = Manager() ?? throw new InvalidOperationException("sem conexão de internet para compartilhar");
        var result = await manager.StartTetheringAsync().AsTask(cancellationToken).ConfigureAwait(true);
        if (result.Status != TetheringOperationStatus.Success)
        {
            throw new InvalidOperationException(Describe(result.Status, result.AdditionalErrorMessage));
        }

        AppLog.Write("Hotspot ligado pelo Mo baile.");
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Manager() is not { } manager || manager.TetheringOperationalState == TetheringOperationalState.Off)
        {
            return;
        }

        var result = await manager.StopTetheringAsync().AsTask(cancellationToken).ConfigureAwait(true);
        if (result.Status != TetheringOperationStatus.Success)
        {
            throw new InvalidOperationException(Describe(result.Status, result.AdditionalErrorMessage));
        }

        AppLog.Write("Hotspot desligado pelo Mo baile.");
    }

    private static NetworkOperatorTetheringManager? Manager()
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        if (profile is null)
        {
            return null;
        }

        return NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(profile) == TetheringCapability.Enabled
            ? NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile)
            : null;
    }

    private static string Describe(TetheringOperationStatus status, string? extra)
    {
        var text = status switch
        {
            TetheringOperationStatus.WiFiDeviceOff => "o Wi-Fi do PC está desligado",
            TetheringOperationStatus.BluetoothDeviceOff => "o Bluetooth do PC está desligado",
            TetheringOperationStatus.OperationInProgress => "o Windows ainda está mexendo no hotspot",
            TetheringOperationStatus.MobileBroadbandDeviceOff => "a conexão móvel está desligada",
            TetheringOperationStatus.EntitlementCheckFailure or TetheringOperationStatus.EntitlementCheckTimeout =>
                "a operadora não liberou o compartilhamento",
            _ => $"o Windows respondeu {status}",
        };
        return string.IsNullOrWhiteSpace(extra) ? text : $"{text}: {extra.Trim()}";
    }
}
