using CommunityToolkit.Mvvm.ComponentModel;
using MoBaile.Core.Dto;

namespace MoBaile.Core.Engine;

/// <summary>Leva uma ação para a thread da interface. O app WinUI usa a DispatcherQueue.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>Executa na hora: testes e ferramentas de linha de comando.</summary>
public sealed class InlineDispatcher : IUiDispatcher
{
    public static readonly InlineDispatcher Instance = new();

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
    }
}

/// <summary>Estado da conexão com o motor, como a barra de status mostra.</summary>
public enum EngineStatus
{
    Stopped,
    Starting,
    Ready,
    Failed,
}

/// <summary>O que a sessão precisa do motor: o cliente pronto, ou a queda.</summary>
public interface IEngineConnector
{
    Task<(EngineClient Client, Func<Task> Stop, Func<IReadOnlyList<string>> StderrTail)> ConnectAsync(CancellationToken cancellationToken);
}

/// <summary>Sobe o motor como processo, pelo <see cref="EngineLocator"/>.</summary>
public sealed class ProcessEngineConnector(string appDirectory, EngineLocator? locator = null) : IEngineConnector
{
    private readonly EngineLocator _locator = locator ?? new EngineLocator();

    public Task<(EngineClient Client, Func<Task> Stop, Func<IReadOnlyList<string>> StderrTail)> ConnectAsync(CancellationToken cancellationToken)
    {
        var launch = _locator.Locate(appDirectory);
        var process = EngineProcess.Start(launch);
        return Task.FromResult<(EngineClient, Func<Task>, Func<IReadOnlyList<string>>)>(
            (process.Client, process.StopAsync, () => process.Stderr.Tail(12)));
    }
}

/// <summary>
/// A conexão única com o motor, dividida por todas as telas (como o
/// <c>EngineSession.swift</c>). Faz o handshake, guarda o aparelho escolhido,
/// leva cada notificação para a thread da interface e diz em português por
/// que o motor caiu.
/// </summary>
public sealed class EngineSession : ObservableObject, IAsyncDisposable
{
    private readonly IEngineConnector _connector;
    private readonly IUiDispatcher _dispatcher;
    private EngineClient? _client;
    private Func<Task>? _stop;
    private Func<IReadOnlyList<string>>? _stderr;
    private EngineStatus _status = EngineStatus.Stopped;
    private string? _statusMessage;
    private string? _engineVersion;
    private string? _logPath;
    private string? _deviceId;
    private string _platform = "android";

    public EngineSession(IEngineConnector connector, IUiDispatcher dispatcher)
    {
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>Notificações do motor, já na thread da interface.</summary>
    public event Action<EngineNotification>? Notification;

    /// <summary>Notificações na thread de leitura. Só para o que não mexe em tela (quadros do espelho).</summary>
    public event Action<EngineNotification>? NotificationOffUiThread;

    public EngineStatus Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string? EngineVersion
    {
        get => _engineVersion;
        private set => SetProperty(ref _engineVersion, value);
    }

    public string? LogPath
    {
        get => _logPath;
        private set => SetProperty(ref _logPath, value);
    }

    public string? DeviceId
    {
        get => _deviceId;
        private set => SetProperty(ref _deviceId, value);
    }

    public string Platform
    {
        get => _platform;
        private set => SetProperty(ref _platform, value);
    }

    public bool IsReady => Status == EngineStatus.Ready;

    public IUiDispatcher Dispatcher => _dispatcher;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (Status is EngineStatus.Starting or EngineStatus.Ready)
        {
            return;
        }

        Status = EngineStatus.Starting;
        StatusMessage = "Ligando o motor…";
        try
        {
            var (client, stop, stderr) = await _connector.ConnectAsync(cancellationToken).ConfigureAwait(false);
            _client = client;
            _stop = stop;
            _stderr = stderr;
            client.NotificationReceived += OnNotification;
            client.Terminated += OnTerminated;
            var hello = await client.HelloAsync(EngineLocator.ClientName, cancellationToken).ConfigureAwait(false);
            _dispatcher.Post(() =>
            {
                EngineVersion = hello.EngineVersion;
                LogPath = hello.LogPath;
                Status = EngineStatus.Ready;
                StatusMessage = $"Motor {hello.EngineVersion} pronto.";
                OnPropertyChanged(nameof(IsReady));
            });
        }
        catch (EngineException exc)
        {
            await FailAsync(exc.Message).ConfigureAwait(false);
            throw;
        }
    }

    private async Task FailAsync(string message)
    {
        var detail = _stderr?.Invoke() ?? [];
        var text = detail.Count == 0 ? message : $"{message}\n\nÚltimas linhas do motor:\n{string.Join('\n', detail)}";
        _dispatcher.Post(() =>
        {
            Status = EngineStatus.Failed;
            StatusMessage = text;
            OnPropertyChanged(nameof(IsReady));
        });
        if (_stop is not null)
        {
            await _stop().ConfigureAwait(false);
        }
    }

    private void OnTerminated(string reason)
    {
        if (Status == EngineStatus.Stopped)
        {
            return;
        }

        var log = LogPath is null ? string.Empty : $" O log está em {LogPath}.";
        _ = FailAsync($"O motor parou: {reason}{log}");
    }

    private void OnNotification(EngineNotification notification)
    {
        NotificationOffUiThread?.Invoke(notification);
        if (notification.Method == "device.changed")
        {
            var changed = EngineJson.Deserialize<DeviceChanged>(notification.Params);
            _dispatcher.Post(() =>
            {
                Platform = changed.Platform;
                DeviceId = changed.DeviceId;
            });
        }

        // Quadro não passa pela thread da interface: quem desenha decodifica fora dela.
        if (notification.Method != "stream.frame")
        {
            _dispatcher.Post(() => Notification?.Invoke(notification));
        }
    }

    private EngineClient Client => _client is not null && Status == EngineStatus.Ready
        ? _client
        : throw new EngineException(EngineFailure.NotStarted, "O motor ainda não está pronto.");

    public Task<T> CallAsync<T>(string method, object? parameters = null, CancellationToken cancellationToken = default) =>
        Client.CallAsync<T>(method, parameters, cancellationToken);

    public Task<System.Text.Json.JsonElement> CallAsync(string method, object? parameters = null, CancellationToken cancellationToken = default) =>
        Client.CallAsync(method, parameters, cancellationToken);

    /// <summary>Escolhe o alvo e liga o vigia de aparelhos.</summary>
    public async Task SelectDeviceAsync(string platform, string deviceId, CancellationToken cancellationToken = default)
    {
        var selected = await CallAsync<SelectedDevice>(
            "session.select_device",
            new Dictionary<string, object?> { ["platform"] = platform, ["device_id"] = deviceId },
            cancellationToken).ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            Platform = selected.Platform;
            DeviceId = selected.DeviceId;
        });
    }

    public async ValueTask DisposeAsync()
    {
        Status = EngineStatus.Stopped;
        if (_client is not null)
        {
            _client.NotificationReceived -= OnNotification;
            _client.Terminated -= OnTerminated;
        }

        if (_stop is not null)
        {
            await _stop().ConfigureAwait(false);
        }
    }
}
