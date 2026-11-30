using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MoBaile.Core.Engine;

namespace MoBaile.Core.Tests;

/// <summary>
/// Motor falso em memória, ligado ao <see cref="EngineClient"/> por pipes
/// anônimos de verdade (os mesmos do stdio de um processo). Cada pedido vai
/// para <see cref="Handler"/>, que devolve o <c>result</c>, lança
/// <see cref="FakeError"/> ou devolve nulo para não responder.
/// </summary>
internal sealed class FakeEngine : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly AnonymousPipeServerStream _toClient = new(PipeDirection.Out);
    private readonly AnonymousPipeClientStream _clientReads;
    private readonly AnonymousPipeServerStream _fromClient = new(PipeDirection.In);
    private readonly AnonymousPipeClientStream _clientWrites;
    private readonly StreamWriter _out;
    private readonly StreamReader _in;
    private readonly Task _loop;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public FakeEngine(Func<string, JsonElement, object?>? handler = null)
    {
        Handler = handler ?? ((_, _) => new { });
        _clientReads = new AnonymousPipeClientStream(PipeDirection.In, _toClient.ClientSafePipeHandle);
        _clientWrites = new AnonymousPipeClientStream(PipeDirection.Out, _fromClient.ClientSafePipeHandle);
        _out = new StreamWriter(_toClient, Utf8) { AutoFlush = true, NewLine = "\n" };
        _in = new StreamReader(_fromClient, Utf8);
        Client = new EngineClient(new StreamReader(_clientReads, Utf8), new StreamWriter(_clientWrites, Utf8));
        Client.Start();
        _loop = Task.Run(LoopAsync);
    }

    public Func<string, JsonElement, object?> Handler { get; set; }

    public EngineClient Client { get; }

    /// <summary>Cada linha crua que o cliente mandou, na ordem.</summary>
    public ConcurrentQueue<string> Received { get; } = new();

    public static HelloSpec Hello(double timeout = 15, int protocol = EngineClient.ProtocolVersion) => new(timeout, protocol);

    private async Task LoopAsync()
    {
        while (await _in.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            Received.Enqueue(line);
            var message = JsonNode.Parse(line)!.AsObject();
            if (!message.ContainsKey("id"))
            {
                continue;
            }

            var id = message["id"]!.GetValue<long>();
            var method = message["method"]!.GetValue<string>();
            var parameters = JsonSerializer.SerializeToElement(message["params"]);
            object? result;
            try
            {
                result = Handler(method, parameters);
            }
            catch (FakeError error)
            {
                await SendAsync(new
                {
                    jsonrpc = "2.0",
                    id,
                    error = new { code = error.RpcCode, message = error.Message, data = new { code = error.Code, message = error.Message } },
                }).ConfigureAwait(false);
                continue;
            }

            if (result is HelloSpec spec)
            {
                result = new
                {
                    protocol_version = spec.Protocol,
                    engine_version = "9.9.9",
                    capabilities = new[] { "cancel" },
                    methods = new Dictionary<string, object>
                    {
                        ["lento.metodo"] = new { lane = "fast", timeout_s = spec.Timeout, progress = false },
                    },
                    notifications = Array.Empty<string>(),
                    log_path = "C:\\logs\\engine.log",
                };
            }

            if (result is not null)
            {
                await SendAsync(new { jsonrpc = "2.0", id, result }).ConfigureAwait(false);
            }
        }
    }

    public async Task SendAsync(object message)
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _out.WriteAsync(JsonSerializer.Serialize(message) + "\n").ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task NotifyAsync(string method, object parameters) => SendAsync(new { jsonrpc = "2.0", method, @params = parameters });

    /// <summary>Simula a morte do motor: fecha o stdout dele.</summary>
    public void CloseOutput() => _toClient.Dispose();

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync().ConfigureAwait(false);
        _toClient.Dispose();
        _clientWrites.Dispose();
        await Task.WhenAny(_loop, Task.Delay(2000)).ConfigureAwait(false);
        _fromClient.Dispose();
        _clientReads.Dispose();
        _writeLock.Dispose();
    }

    internal sealed record HelloSpec(double Timeout, int Protocol);
}

internal sealed class FakeError(string code, string message, int rpcCode = -32000) : Exception(message)
{
    public string Code { get; } = code;

    public int RpcCode { get; } = rpcCode;
}

/// <summary>Conector que entrega o cliente do motor falso para a <see cref="EngineSession"/>.</summary>
internal sealed class FakeConnector(FakeEngine engine) : IEngineConnector
{
    public Task<(EngineClient Client, Func<Task> Stop, Func<IReadOnlyList<string>> StderrTail)> ConnectAsync(CancellationToken cancellationToken) =>
        Task.FromResult<(EngineClient, Func<Task>, Func<IReadOnlyList<string>>)>((engine.Client, () => Task.CompletedTask, () => []));
}
