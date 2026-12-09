namespace MoBaile.Core.Engine;

/// <summary>Como subir o motor: programa, argumentos, ambiente e pasta.</summary>
public sealed record EngineLaunch(
    string Python,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    string WorkingDirectory,
    bool Bundled);

/// <summary>
/// Acha o Python e o motor, na mesma ordem do <c>EngineLocator.swift</c>:
/// <list type="number">
/// <item><b>Embutido</b>: <c>engine\python\python.exe</c> ao lado do app, com o
/// motor em <c>engine\src</c>. O <c>python3XX._pth</c> do pacote fixa o
/// <c>sys.path</c>: nada do PYTHONPATH do usuário entra.</item>
/// <item><b>Desenvolvimento</b>: <c>MOBAILE_PYTHON</c> e <c>MOBAILE_ENGINE_SRC</c>,
/// ou o <c>engine/src</c> do repositório subindo a partir do app, com o Python
/// do PATH.</item>
/// </list>
/// Não toca o disco diretamente: recebe as funções de consulta, para os
/// testes montarem qualquer cenário.
/// </summary>
public sealed class EngineLocator
{
    public const string ClientName = "MoBaile-Windows";

    /// <summary>%LOCALAPPDATA%\Mo baile: pasta de trabalho do motor embutido.</summary>
    public static string DataDirectory { get; } = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Mo baile");

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string?> _env;
    private readonly Func<string, string?> _which;

    public EngineLocator(Func<string, bool>? fileExists = null, Func<string, string?>? env = null, Func<string, string?>? which = null)
    {
        _fileExists = fileExists ?? File.Exists;
        _env = env ?? System.Environment.GetEnvironmentVariable;
        _which = which ?? WhichOnPath;
    }

    /// <summary>Monta o lançamento, ou explica o que falta em português.</summary>
    public EngineLaunch Locate(string appDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // UTF-8 no stdio e nos filhos do motor (o script do flow imprime emoji).
            ["PYTHONUTF8"] = "1",
            ["PYTHONIOENCODING"] = "utf-8",
            // O app não deixa .pyc na pasta de instalação (Program Files é só leitura).
            ["PYTHONDONTWRITEBYTECODE"] = "1",
            ["MOBAILE_CLIENT"] = ClientName,
        };

        var bundledPython = Path.Combine(appDirectory, "engine", "python", "python.exe");
        var bundledSrc = Path.Combine(appDirectory, "engine", "src");
        if (_fileExists(bundledPython) && _fileExists(Path.Combine(bundledSrc, "mobaile", "__init__.py")))
        {
            // -s: sem site-packages do usuário. O ._pth já isola o sys.path.
            // A pasta de trabalho é a de dados, não a do app: o servidor adb
            // que o motor sobe continua no ar depois que o app fecha e herda
            // essa pasta. Com a pasta do app, ela ficava presa e não dava para
            // atualizar nem apagar o Mo baile enquanto o adb rodasse.
            // tools\ios: go-ios e o WebDriverAgent que vão no pacote
            // (tools/windows/ios-tools.json); o motor procura o ios.exe ali.
            environment["MOBAILE_TOOLS_DIR"] = Path.Combine(appDirectory, "tools", "ios");
            // tools\android: o scrcpy do pacote (tools\android\scrcpy\scrcpy.exe).
            environment["MOBAILE_ANDROID_TOOLS_DIR"] = Path.Combine(appDirectory, "tools", "android");
            environment["MOBAILE_AIRPLAY_TOOLS_DIR"] = Path.Combine(appDirectory, "tools", "airplay");
            return new EngineLaunch(bundledPython, ["-X", "utf8", "-s", "-m", "mobaile.rpc"], environment, DataDirectory, Bundled: true);
        }

        var src = _env("MOBAILE_ENGINE_SRC");
        if (string.IsNullOrWhiteSpace(src) || !_fileExists(Path.Combine(src, "mobaile", "__init__.py")))
        {
            src = FindRepositoryEngine(appDirectory);
        }

        if (src is null)
        {
            throw new EngineException(
                EngineFailure.NotStarted,
                "Não encontrei o motor do Mo baile. Reinstale o app, ou, num clone do repositório, defina MOBAILE_ENGINE_SRC com a pasta engine\\src.");
        }

        var python = _env("MOBAILE_PYTHON");
        if (string.IsNullOrWhiteSpace(python) || !_fileExists(python))
        {
            python = _which("python") ?? _which("python3") ?? _which("py");
        }

        if (python is null)
        {
            throw new EngineException(
                EngineFailure.NotStarted,
                "Não encontrei o Python 3.10 ou mais novo. Instale pelo winget (winget install Python.Python.3.13) ou defina MOBAILE_PYTHON.");
        }

        environment["PYTHONPATH"] = src;
        var args = python.EndsWith("py.exe", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(python) == "py"
            ? new[] { "-3", "-X", "utf8", "-m", "mobaile.rpc" }
            : new[] { "-X", "utf8", "-m", "mobaile.rpc" };
        return new EngineLaunch(python, args, environment, Directory.GetParent(src)?.Parent?.FullName ?? appDirectory, Bundled: false);
    }

    private string? FindRepositoryEngine(string start)
    {
        var dir = new DirectoryInfo(start);
        for (var depth = 0; dir is not null && depth < 10; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "engine", "src");
            if (_fileExists(Path.Combine(candidate, "mobaile", "__init__.py")))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? WhichOnPath(string name)
    {
        var path = System.Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", ".bat" } : new[] { string.Empty };
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir, name + ext);
                // O "python.exe" de WindowsApps é o atalho da Microsoft Store:
                // sem Python instalado, ele abre a loja em vez de rodar.
                if (File.Exists(candidate) && !candidate.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
