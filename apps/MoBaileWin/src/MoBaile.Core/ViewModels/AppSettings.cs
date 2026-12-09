using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MoBaile.Core.ViewModels;

/// <summary>Onde as preferências do app ficam. O app usa um JSON; os testes, a memória.</summary>
public interface ISettingsStore
{
    /// <summary>Tudo o que está guardado (chave → valor JSON).</summary>
    IReadOnlyDictionary<string, JsonElement> Load();

    void Save(IReadOnlyDictionary<string, JsonElement> values);
}

/// <summary>
/// Preferências em <c>%LOCALAPPDATA%\Mo baile\settings.json</c>. O app é sem
/// pacote, então o <c>ApplicationData.LocalSettings</c> não está disponível.
/// Arquivo ilegível vale como vazio (o app abre com o padrão).
/// </summary>
public sealed class JsonFileSettingsStore(string path) : ISettingsStore
{
    public static string DefaultPath { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mo baile", "settings.json");

    public string Path { get; } = path;

    public IReadOnlyDictionary<string, JsonElement> Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return new Dictionary<string, JsonElement>();
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(Path));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
                : new Dictionary<string, JsonElement>();
        }
        catch (Exception exc) when (exc is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Dictionary<string, JsonElement>();
        }
    }

    public void Save(IReadOnlyDictionary<string, JsonElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var obj = new JsonObject();
            foreach (var (k, v) in values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                obj[k] = JsonNode.Parse(v.GetRawText());
            }

            // Grava ao lado e troca: um app fechado no meio não deixa o arquivo pela metade.
            var temp = Path + ".tmp";
            File.WriteAllText(temp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, Path, overwrite: true);
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException)
        {
            // Sem gravar, a preferência vale só nesta sessão.
        }
    }
}

/// <summary>Guarda em memória (testes).</summary>
public sealed class MemorySettingsStore : ISettingsStore
{
    public Dictionary<string, JsonElement> Values { get; } = [];

    public int Saves { get; private set; }

    public IReadOnlyDictionary<string, JsonElement> Load() => new Dictionary<string, JsonElement>(Values);

    public void Save(IReadOnlyDictionary<string, JsonElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Values.Clear();
        foreach (var (k, v) in values)
        {
            Values[k] = v;
        }

        Saves++;
    }
}

/// <summary>Aparência do app: a do Windows, clara ou escura (o seletor Aparência do Mac).</summary>
public enum ThemePreference
{
    System,
    Light,
    Dark,
}

/// <summary>
/// As preferências do app no Windows, com as mesmas chaves de ideia do Mac
/// (aparência, abrir o app antes do fluxo, gravar vídeo da execução,
/// desempenho) e as do Windows (reduzir animações, boas-vindas, comandos
/// recentes da paleta). Cada mudança grava na hora.
/// </summary>
public sealed class AppSettings : ObservableObject
{
    public const string ThemeKey = "aparencia";
    public const string ReduceMotionKey = "reduzir_animacoes";
    public const string FlowLaunchAppKey = "fluxo.abrir_app_antes";
    public const string RecordVideoKey = "execucao.gravar_video";
    public const string PerfPreferenceKey = "desempenho";
    public const string WelcomeShownKey = "boas_vindas_vistas";
    public const string RecentCommandsKey = "paleta.recentes";
    public const int MaxRecentCommands = 8;

    private static readonly string[] PerfOptions = ["auto", "completo", "equilibrado", "leve"];

    private readonly ISettingsStore _store;
    private readonly Dictionary<string, JsonElement> _values;

    public AppSettings(ISettingsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _values = new Dictionary<string, JsonElement>(store.Load());
    }

    public ThemePreference Theme
    {
        get => GetString(ThemeKey) switch
        {
            "claro" => ThemePreference.Light,
            "escuro" => ThemePreference.Dark,
            _ => ThemePreference.System,
        };
        set => Set(ThemeKey, value switch
        {
            ThemePreference.Light => "claro",
            ThemePreference.Dark => "escuro",
            _ => "sistema",
        }, nameof(Theme));
    }

    /// <summary>Corta as animações do app mesmo com os efeitos de animação do Windows ligados.</summary>
    public bool ReduceMotion
    {
        get => GetBool(ReduceMotionKey, false);
        set => Set(ReduceMotionKey, value, nameof(ReduceMotion));
    }

    /// <summary>Execução de fluxos: fechar e abrir o app gravado antes do primeiro passo (só Android).</summary>
    public bool FlowLaunchApp
    {
        get => GetBool(FlowLaunchAppKey, false);
        set => Set(FlowLaunchAppKey, value, nameof(FlowLaunchApp));
    }

    /// <summary>Execução: gravar vídeo junto (o padrão do Mac é ligado).</summary>
    public bool RecordVideo
    {
        get => GetBool(RecordVideoKey, true);
        set => Set(RecordVideoKey, value, nameof(RecordVideo));
    }

    /// <summary><c>auto</c>, <c>completo</c>, <c>equilibrado</c> ou <c>leve</c> (o <c>perf.set_preference</c> do motor).</summary>
    public string PerfPreference
    {
        get => GetString(PerfPreferenceKey) is { } p && PerfOptions.Contains(p) ? p : "auto";
        set => Set(PerfPreferenceKey, PerfOptions.Contains(value) ? value : "auto", nameof(PerfPreference));
    }

    public bool WelcomeShown
    {
        get => GetBool(WelcomeShownKey, false);
        set => Set(WelcomeShownKey, value, nameof(WelcomeShown));
    }

    /// <summary>Ids dos comandos usados por último na paleta, o mais recente primeiro.</summary>
    public IReadOnlyList<string> RecentCommands =>
        _values.TryGetValue(RecentCommandsKey, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
            : [];

    public void RememberCommand(string id)
    {
        var lista = RecentCommands.Where(c => c != id).Prepend(id).Take(MaxRecentCommands).ToArray();
        Set(RecentCommandsKey, lista, nameof(RecentCommands));
    }

    /// <summary>Volta tudo ao padrão (o arquivo fica vazio).</summary>
    public void Reset()
    {
        _values.Clear();
        _store.Save(_values);
        foreach (var nome in new[] { nameof(Theme), nameof(ReduceMotion), nameof(FlowLaunchApp), nameof(RecordVideo), nameof(PerfPreference), nameof(WelcomeShown), nameof(RecentCommands) })
        {
            OnPropertyChanged(nome);
        }
    }

    private string? GetString(string key) =>
        _values.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private bool GetBool(string key, bool fallback) =>
        _values.TryGetValue(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    private void Set<T>(string key, T value, string property)
    {
        var novo = JsonSerializer.SerializeToElement(value);
        if (_values.TryGetValue(key, out var atual) && atual.GetRawText() == novo.GetRawText())
        {
            return;
        }

        _values[key] = novo;
        _store.Save(_values);
        OnPropertyChanged(property);
    }
}
