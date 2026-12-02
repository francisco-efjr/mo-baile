using System.Diagnostics;
using System.Text;

namespace MoBaile.Core.Engine;

/// <summary>Últimas linhas do stderr do motor, para a mensagem de queda.</summary>
public sealed class EngineLogLines
{
    private readonly int _capacity;
    private readonly Queue<string> _lines = new();
    private readonly Lock _gate = new();

    public EngineLogLines(int capacity = 200)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    public void Add(string line)
    {
        lock (_gate)
        {
            _lines.Enqueue(line);
            while (_lines.Count > _capacity)
            {
                _lines.Dequeue();
            }
        }
    }

    public IReadOnlyList<string> Tail(int count)
    {
        lock (_gate)
        {
            return _lines.Skip(Math.Max(0, _lines.Count - count)).ToArray();
        }
    }
}

/// <summary>
/// O motor como processo filho, sem janela de console, conversando por stdin
/// e stdout em UTF-8. Ao fechar: <c>engine.shutdown</c>, fim do stdin, prazo
/// curto e, só então, a árvore inteira encerrada (o adb e o scrcpy que o
/// motor subiu vão junto, sem processo órfão segurando o aparelho).
/// </summary>
public sealed class EngineProcess : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(4);

    private readonly Process _process;
    private int _stopped;

    private EngineProcess(Process process, EngineClient client, EngineLogLines stderr)
    {
        _process = process;
        Client = client;
        Stderr = stderr;
    }

    public EngineClient Client { get; }

    public EngineLogLines Stderr { get; }

    public int ProcessId => _process.Id;

    /// <summary>O processo saiu. Depois do <see cref="StopAsync"/>, sempre verdadeiro.</summary>
    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true; // já descartado pelo StopAsync
            }
        }
    }

    public static EngineProcess Start(EngineLaunch launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        Directory.CreateDirectory(launch.WorkingDirectory);
        var info = new ProcessStartInfo(launch.Python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            StandardInputEncoding = Utf8NoBom,
            WorkingDirectory = launch.WorkingDirectory,
        };
        foreach (var arg in launch.Arguments)
        {
            info.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in launch.Environment)
        {
            info.Environment[key] = value;
        }

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        try
        {
            if (!process.Start())
            {
                throw new EngineException(EngineFailure.NotStarted, $"O motor não subiu com {launch.Python}.");
            }
        }
        catch (System.ComponentModel.Win32Exception exc)
        {
            process.Dispose();
            throw new EngineException(EngineFailure.NotStarted, $"Não consegui rodar {launch.Python}: {exc.Message}", inner: exc);
        }

        var stderr = new EngineLogLines();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stderr.Add(e.Data);
            }
        };
        process.BeginErrorReadLine();

        var client = new EngineClient(process.StandardOutput, process.StandardInput);
        client.Start();
        return new EngineProcess(process, client, stderr);
    }

    /// <summary>Desmonte em ordem. Idempotente.</summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 1)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await Client.CallAsync("engine.shutdown", cancellationToken: quick.Token).ConfigureAwait(false);
                }
                catch (Exception exc) when (exc is EngineException or OperationCanceledException)
                {
                    // Motor travado ou já saindo: o prazo abaixo resolve.
                }

                try
                {
                    _process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // stdin já fechado.
                }

                using var grace = new CancellationTokenSource(ShutdownGrace);
                try
                {
                    await _process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
        }
        finally
        {
            await Client.DisposeAsync().ConfigureAwait(false);
            _process.Dispose();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
