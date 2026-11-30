using System.Collections.Concurrent;
using System.Text.Json;
using MoBaile.Core.Dto;

namespace MoBaile.Core.Engine;

/// <summary>Notificação empurrada pelo motor (mensagem sem <c>id</c>).</summary>
/// <param name="Method">Nome, como <c>stream.frame</c>.</param>
/// <param name="Params">Os <c>params</c>, já clonados: sobrevivem ao documento lido.</param>
public sealed record EngineNotification(string Method, JsonElement Params);

/// <summary>
/// Cliente JSON-RPC 2.0 do motor, uma mensagem por linha (docs/PROTOCOLO_RPC.md).
/// É o equivalente do <c>EngineClient.swift</c>, com as mesmas três saídas de
/// uma chamada além da resposta:
/// <list type="bullet">
/// <item>o prazo do método (da tabela do <c>engine.hello</c>) estoura e vira
/// <see cref="EngineFailure.Timeout"/>;</item>
/// <item>quem chamou cancela e vira <see cref="OperationCanceledException"/>;</item>
/// <item>o motor morre e vira <see cref="EngineFailure.Terminated"/>.</item>
/// </list>
/// Nas duas primeiras o motor recebe <c>$/cancelRequest</c> para largar o
/// trabalho. Não conhece processo: lê e escreve em texto, e por isso os testes
/// rodam com um motor falso em memória.
/// </summary>
public sealed class EngineClient : IAsyncDisposable
{
    public const int ProtocolVersion = 2;
    public const int RequestCancelledCode = -32800;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly TextReader _reader;
    private readonly TextWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyDictionary<string, MethodSpec> _methods = new Dictionary<string, MethodSpec>();
    private Task? _readLoop;
    private long _nextId;
    private int _terminated;

    public EngineClient(TextReader reader, TextWriter writer)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    /// <summary>
    /// Cada notificação, na ordem em que chegou, na thread de leitura. Quem
    /// mexe em tela leva para a thread da interface.
    /// </summary>
    public event Action<EngineNotification>? NotificationReceived;

    /// <summary>O motor fechou o stdout (saiu ou morreu). Chega uma vez só.</summary>
    public event Action<string>? Terminated;

    /// <summary>Resultado do último <c>engine.hello</c>, ou nulo antes dele.</summary>
    public HelloResult? Hello { get; private set; }

    public bool IsTerminated => Volatile.Read(ref _terminated) == 1;

    public void Start()
    {
        _readLoop ??= Task.Run(ReadLoopAsync);
    }

    /// <summary>Prazo do método: o do <c>engine.hello</c>, ou 15 s.</summary>
    public TimeSpan TimeoutFor(string method) =>
        _methods.TryGetValue(method, out var spec) && spec.TimeoutS > 0
            ? TimeSpan.FromSeconds(spec.TimeoutS)
            : DefaultTimeout;

    /// <summary>
    /// Handshake. Adota a tabela de métodos do motor e recusa versão de
    /// protocolo diferente com a mensagem que o próprio motor escreve.
    /// </summary>
    public async Task<HelloResult> HelloAsync(string client, CancellationToken cancellationToken = default)
    {
        var hello = await CallAsync<HelloResult>(
            "engine.hello",
            new Dictionary<string, object?> { ["protocol_version"] = ProtocolVersion, ["client"] = client },
            cancellationToken).ConfigureAwait(false);
        if (hello.ProtocolVersion != ProtocolVersion)
        {
            throw new EngineException(
                EngineFailure.Domain,
                $"Protocolo incompatível: o front fala a versão {ProtocolVersion} e o motor, a versão {hello.ProtocolVersion}.",
                "incompatible_protocol");
        }

        _methods = hello.Methods;
        Hello = hello;
        return hello;
    }

    public async Task<T> CallAsync<T>(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var result = await CallAsync(method, parameters, cancellationToken).ConfigureAwait(false);
        return EngineJson.Deserialize<T>(result);
    }

    public async Task<JsonElement> CallAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsTerminated)
        {
            throw new EngineException(EngineFailure.Terminated, "O motor não está rodando.");
        }

        var id = Interlocked.Increment(ref _nextId);
        var pending = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = pending;

        var timeout = TimeoutFor(method);
        using var timer = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancellationToken, _lifetime.Token);
        await using var registration = linked.Token.Register(() =>
        {
            if (!_pending.TryRemove(id, out var abandoned))
            {
                return;
            }

            if (cancellationToken.IsCancellationRequested || _lifetime.IsCancellationRequested)
            {
                abandoned.TrySetCanceled(cancellationToken);
            }
            else
            {
                abandoned.TrySetException(new EngineException(
                    EngineFailure.Timeout,
                    $"O motor não respondeu a {method} em {timeout.TotalSeconds:0} s.",
                    "timeout"));
            }

            // O motor larga o trabalho; o resultado que ainda vier é descartado.
            _ = SendQuietlyAsync(new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "$/cancelRequest",
                ["params"] = new Dictionary<string, object?> { ["id"] = id },
            });
        }).ConfigureAwait(false);

        var message = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters ?? new Dictionary<string, object?>(),
        };
        try
        {
            await SendAsync(message).ConfigureAwait(false);
        }
        catch (Exception exc) when (exc is IOException or ObjectDisposedException)
        {
            _pending.TryRemove(id, out _);
            throw new EngineException(EngineFailure.Terminated, "O motor fechou o canal de entrada.", inner: exc);
        }

        return await pending.Task.ConfigureAwait(false);
    }

    private async Task SendAsync(Dictionary<string, object?> message)
    {
        var line = JsonSerializer.Serialize(message, EngineJson.Options);
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // `\n` explícito: o WriteLine do Windows mandaria `\r\n`.
            await _writer.WriteAsync(line + "\n").ConfigureAwait(false);
            await _writer.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task SendQuietlyAsync(Dictionary<string, object?> message)
    {
        try
        {
            await SendAsync(message).ConfigureAwait(false);
        }
        catch (Exception exc) when (exc is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Motor já fora do ar: não há a quem avisar.
        }
    }

    private async Task ReadLoopAsync()
    {
        var reason = "O motor encerrou.";
        try
        {
            while (true)
            {
                var line = await _reader.ReadLineAsync(_lifetime.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.Length > 0)
                {
                    Route(line);
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "O Mo baile encerrou o motor.";
        }
        catch (Exception exc) when (exc is IOException or ObjectDisposedException)
        {
            reason = $"A conexão com o motor caiu: {exc.Message}";
        }
        finally
        {
            Terminate(reason);
        }
    }

    internal void Route(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            // Linha que não é protocolo (um print perdido) não derruba a conexão.
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.Number
                && (root.TryGetProperty("result", out _) || root.TryGetProperty("error", out _)))
            {
                // Resposta de pedido abandonado (prazo, cancelamento) é descartada.
                if (idElement.TryGetInt64(out var id) && _pending.TryRemove(id, out var waiting))
                {
                    Complete(waiting, root);
                }

                return;
            }

            if (root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String)
            {
                var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
                NotificationReceived?.Invoke(new EngineNotification(method.GetString()!, parameters));
            }
        }
    }

    private static void Complete(TaskCompletionSource<JsonElement> waiting, JsonElement root)
    {
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var rpcCode = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
            var message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "Erro do motor." : "Erro do motor.";
            string? code = null;
            if (error.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("code", out var dc) && dc.ValueKind == JsonValueKind.String)
            {
                code = dc.GetString();
            }

            if (rpcCode == RequestCancelledCode || code == "request_cancelled")
            {
                waiting.TrySetCanceled();
                return;
            }

            var failure = rpcCode == -32000 ? EngineFailure.Domain : EngineFailure.Protocol;
            waiting.TrySetException(new EngineException(failure, message, code, rpcCode));
            return;
        }

        waiting.TrySetResult(root.GetProperty("result").Clone());
    }

    private void Terminate(string reason)
    {
        if (Interlocked.Exchange(ref _terminated, 1) == 1)
        {
            return;
        }

        foreach (var id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out var waiting))
            {
                waiting.TrySetException(new EngineException(EngineFailure.Terminated, reason));
            }
        }

        Terminated?.Invoke(reason);
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_readLoop is not null)
        {
            try
            {
                await _readLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // O leitor está preso num read do sistema; o processo vai junto.
            }
        }

        Terminate("O Mo baile encerrou o motor.");
        _lifetime.Dispose();
        _writeLock.Dispose();
    }
}
