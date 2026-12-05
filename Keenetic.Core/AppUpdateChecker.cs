using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace Keenetic.Core;

/// <summary>Информация о последнем релизе приложения на GitHub.</summary>
public sealed record AppUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string? ReleaseNotes,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<string> Assets)
{
    /// <summary>true, если версия в релизе новее установленной.</summary>
    public bool HasUpdate => CompareVersions(LatestVersion, CurrentVersion) > 0;

    internal static int CompareVersions(string left, string right) =>
        Parse(left).CompareTo(Parse(right));

    private static Version Parse(string value)
    {
        var text = value.Trim().TrimStart('v', 'V');
        var cut = text.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) text = text[..cut];

        var parts = text.Split('.');
        var numbers = new int[4];
        for (var index = 0; index < parts.Length && index < numbers.Length; index++)
            int.TryParse(parts[index], out numbers[index]);

        return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
    }
}

/// <summary>
/// Проверка обновлений самого приложения по GitHub Releases.
/// Репозиторий по умолчанию — <see cref="DefaultRepository"/>,
/// переопределяется переменной окружения KEENETIC_UPDATE_REPO (например user/fork).
/// </summary>
public sealed class AppUpdateChecker : IDisposable
{
    public const string DefaultRepository = "ignatyevnik/keenetic-manager";
    public const string RepositoryEnvironmentVariable = "KEENETIC_UPDATE_REPO";

    private readonly HttpClient _http;
    private readonly string _repository;

    public AppUpdateChecker(string? repository = null)
    {
        _repository = NormalizeRepository(
            repository
            ?? Environment.GetEnvironmentVariable(RepositoryEnvironmentVariable)
            ?? DefaultRepository);

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("keenetic-manager", CurrentVersion));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public string Repository => _repository;

    /// <summary>Версия запущенного приложения (AssemblyInformationalVersion из csproj).</summary>
    public static string CurrentVersion
    {
        get
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(AppUpdateChecker).Assembly;
            var version = assembly.GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public static string ReleasePageUrl(string repository) => $"https://github.com/{repository}/releases/latest";

    public async Task<AppUpdateInfo> CheckAsync(CancellationToken cancellationToken = default)
    {
        var uri = new Uri($"https://api.github.com/repos/{_repository}/releases/latest");

        using var response = await _http.GetAsync(uri, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new KeeneticException($"не найден репозиторий {_repository} или в нём ещё нет релизов");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new KeeneticException("GitHub ограничил частоту запросов, попробуйте позже");

        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var tag = ReadString(root, "tag_name") ?? "";
        var releaseUrl = ReadString(root, "html_url") ?? ReleasePageUrl(_repository);
        var notes = ReadString(root, "body");
        DateTimeOffset? published = null;
        if (ReadString(root, "published_at") is { } publishedText
            && DateTimeOffset.TryParse(publishedText, out var parsed))
        {
            published = parsed;
        }

        var assets = new List<string>();
        if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsElement.EnumerateArray())
            {
                var name = ReadString(asset, "name");
                if (!string.IsNullOrEmpty(name)) assets.Add(name!);
            }
        }

        return new AppUpdateInfo(
            CurrentVersion,
            tag.TrimStart('v', 'V'),
            releaseUrl,
            notes,
            published,
            assets);
    }

    public async Task<bool> IsUpdateAvailableAsync(CancellationToken cancellationToken = default) =>
        (await CheckAsync(cancellationToken)).HasUpdate;

    /// <summary>Открыть страницу релиза в системном браузере (Windows/macOS/Linux).</summary>
    public static void OpenReleasePage(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // нет графической сессии / xdg-open — просто игнорируем
        }
    }

    private static string NormalizeRepository(string repository)
    {
        var text = repository.Trim().Trim('/').Replace("https://github.com/", "", StringComparison.OrdinalIgnoreCase);
        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : DefaultRepository;
    }

    private static string? ReadString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    public void Dispose() => _http.Dispose();
}
