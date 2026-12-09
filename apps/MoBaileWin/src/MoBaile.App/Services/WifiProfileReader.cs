using System.Diagnostics;
using System.Xml.Linq;
using MoBaile.Core.ViewModels;
using Windows.Networking.Connectivity;

namespace MoBaile.App.Services;

/// <summary>
/// Rede atual do PC (WinRT) e senha do perfil Wi-Fi salvo, por
/// <c>netsh wlan export profile ... key=clear</c> numa pasta temporária. O XML
/// não depende do idioma do Windows (<c>authentication</c>, <c>keyMaterial</c>).
/// O arquivo é apagado na hora e a senha nunca vai para log.
/// </summary>
internal sealed class WifiProfileReader : IWifiProfileReader
{
    private static readonly TimeSpan NetshTimeout = TimeSpan.FromSeconds(10);

    public Task<PcNetwork> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is null)
            {
                return Task.FromResult(new PcNetwork(PcNetworkKind.None));
            }

            if (profile.IsWlanConnectionProfile)
            {
                var ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid();
                return Task.FromResult(new PcNetwork(PcNetworkKind.Wifi, string.IsNullOrWhiteSpace(ssid) ? profile.ProfileName : ssid));
            }

            return Task.FromResult(new PcNetwork(PcNetworkKind.Wired));
        }
        catch (Exception exc) when (exc is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLog.Write($"Rede do PC não identificada: {exc.Message}");
            return Task.FromResult(new PcNetwork(PcNetworkKind.None));
        }
    }

    public async Task<WifiSecret?> ReadSecretAsync(string ssid, CancellationToken cancellationToken = default)
    {
        // Aspas no nome quebrariam o argumento do netsh: sem QR, só o texto.
        if (string.IsNullOrWhiteSpace(ssid) || ssid.Contains('"', StringComparison.Ordinal))
        {
            return null;
        }

        var folder = Path.Combine(Path.GetTempPath(), "mobaile-wifi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var info = new ProcessStartInfo("netsh")
            {
                Arguments = $"wlan export profile name=\"{ssid}\" key=clear folder=\"{folder}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(NetshTimeout);
            _ = process.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                AppLog.Write("netsh não respondeu em 10 s ao exportar o perfil Wi-Fi.");
                return null;
            }

            var file = Directory.EnumerateFiles(folder, "*.xml").FirstOrDefault();
            if (file is null)
            {
                AppLog.Write($"netsh não exportou o perfil Wi-Fi (código {process.ExitCode}).");
                return null;
            }

            return Parse(XDocument.Load(file));
        }
        catch (Exception exc) when (exc is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            // Só o tipo: a mensagem do XML poderia trazer trecho do arquivo.
            AppLog.Write($"Perfil Wi-Fi não lido ({exc.GetType().Name}).");
            return null;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
            {
                AppLog.Write($"Não consegui apagar a pasta temporária do perfil Wi-Fi: {folder}");
            }
        }
    }

    /// <summary>Segurança do perfil: <c>open</c> sem chave vira rede aberta; senão, a chave em claro.</summary>
    internal static WifiSecret? Parse(XDocument document)
    {
        string? Value(string name) => document.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

        var authentication = Value("authentication");
        var key = Value("keyMaterial");
        if (string.Equals(authentication, "open", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(key))
        {
            return new WifiSecret(true, null);
        }

        return string.IsNullOrEmpty(key) ? null : new WifiSecret(false, key);
    }
}
