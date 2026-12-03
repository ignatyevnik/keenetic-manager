using System.Text.Json;

namespace Keenetic.Core;

/// <summary>
/// Чтение/запись settings.json.
/// Windows: %APPDATA%\KeeneticManager\settings.json
/// Linux/macOS: $XDG_CONFIG_HOME/keenetic/settings.json (по умолчанию ~/.config/keenetic)
/// Переопределяется переменной окружения KEENETIC_CONFIG_DIR.
/// </summary>
public static class SettingsStore
{
    public const string ProductFolder = "KeeneticManager";
    public const string EnvConfigDir = "KEENETIC_CONFIG_DIR";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string ConfigDirectory { get; } = ResolveDirectory();

    public static string DefaultPath => Path.Combine(ConfigDirectory, "settings.json");

    private static string ResolveDirectory()
    {
        var custom = Environment.GetEnvironmentVariable(EnvConfigDir);
        if (!string.IsNullOrWhiteSpace(custom))
        {
            try { return Path.GetFullPath(custom); } catch { /* ignore */ }
        }

        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductFolder);

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var root = !string.IsNullOrWhiteSpace(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(root, "keenetic");
    }

    public static bool Exists(string? path = null) => File.Exists(path ?? DefaultPath);

    /// <summary>Читает настройки. Если файла нет — ищет устаревший settings.json рядом с исполняемым файлом.</summary>
    public static AppSettings Load(string? path = null)
    {
        var target = path ?? DefaultPath;

        if (TryLoadFile(target) is { } loaded)
            return loaded;

        var legacy = Path.Combine(AppContext.BaseDirectory, "settings.json");
        if (!string.Equals(legacy, target, StringComparison.OrdinalIgnoreCase) && TryLoadFile(legacy) is { } old)
            return old;

        return new AppSettings();
    }

    private static AppSettings? TryLoadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(AppSettings settings, string? path = null)
    {
        var target = path ?? DefaultPath;
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(target, json);
        RestrictPermissions(target);
    }

    /// <summary>Удаляет сохранённые настройки (адреса, логины, пароли).</summary>
    public static void Delete(string? path = null)
    {
        var target = path ?? DefaultPath;
        if (File.Exists(target))
            File.Delete(target);
    }

    /// <summary>Пароли лежат в файле открытым текстом — ограничиваем доступ владельцем.</summary>
    private static void RestrictPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
            // файловая система может не поддерживать chmod
        }
    }
}
