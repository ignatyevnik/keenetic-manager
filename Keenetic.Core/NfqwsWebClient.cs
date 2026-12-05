using System.Net;
using System.Text.Json;

namespace Keenetic.Core;

/// <summary>
/// Клиент веб-панели nfqws-keenetic-web (http://роутер:90, index.php, параметр cmd).
/// Все запросы — POST form-urlencoded, сессия в cookie.
/// </summary>
public sealed class NfqwsWebClient : IDisposable
{
    private readonly AppSettings _settings;
    private readonly HttpClient _http;
    private bool _loggedIn;

    public NfqwsWebClient(AppSettings settings)
    {
        _settings = settings;

        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true,
        };

        if (settings.AllowUntrustedTls)
            handler.ServerCertificateCustomValidationCallback = static (_, _, _, _) => true;

        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        _http.BaseAddress = BuildBaseAddress(settings.NfqwsWebUrl);
    }

    private static Uri BuildBaseAddress(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new KeeneticException("не задан адрес веб-панели NFQWS (например http://192.168.1.1:90)");

        var normalized = url.Trim().TrimEnd('/');
        if (!normalized.Contains("://", StringComparison.Ordinal))
            normalized = "http://" + normalized;

        return new Uri(normalized + "/", UriKind.Absolute);
    }

    public async Task<string> SendAsync(
        string command,
        IDictionary<string, string>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureLoginAsync(cancellationToken);
        return await SendCoreAsync(command, parameters, cancellationToken);
    }

    private async Task<string> SendCoreAsync(
        string command,
        IDictionary<string, string>? parameters,
        CancellationToken cancellationToken,
        bool retry = true)
    {
        var form = new List<KeyValuePair<string, string>> { new("cmd", command) };
        if (parameters is not null)
            foreach (var pair in parameters) form.Add(new(pair.Key, pair.Value));

        using var content = new FormUrlEncodedContent(form);
        using var response = await _http.PostAsync("index.php", content, cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized && retry)
        {
            _loggedIn = false;
            await EnsureLoginAsync(cancellationToken, force: true);
            return await SendCoreAsync(command, parameters, cancellationToken, retry: false);
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new KeeneticException($"веб-панель NFQWS: HTTP {(int)response.StatusCode} {body}".Trim());

        return body;
    }

    private async Task EnsureLoginAsync(CancellationToken cancellationToken, bool force = false)
    {
        if (_loggedIn && !force) return;

        var form = new List<KeyValuePair<string, string>>
        {
            new("cmd", "login"),
            new("user", _settings.NfqwsWebLogin),
            new("password", _settings.NfqwsWebPass),
        };

        using var content = new FormUrlEncodedContent(form);
        using var response = await _http.PostAsync("index.php", content, cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new KeeneticException("веб-панель NFQWS: неверный логин или пароль");

        response.EnsureSuccessStatusCode();
        _loggedIn = true;
    }

    // ---------- статус ----------

    public async Task<JsonElement?> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var body = await SendAsync("status", null, cancellationToken);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    public async Task<bool> IsServiceRunningAsync(CancellationToken cancellationToken = default)
    {
        var status = await GetStatusAsync(cancellationToken);
        return status is { ValueKind: JsonValueKind.Object } element
               && element.TryGetProperty("service", out var service)
               && service.ValueKind == JsonValueKind.True;
    }

    // ---------- файлы ----------

    public async Task<IReadOnlyList<string>> GetFileNamesAsync(string? type = null, CancellationToken cancellationToken = default)
    {
        var parameters = type is null ? null : new Dictionary<string, string> { ["type"] = type };
        var body = await SendAsync("filenames", parameters, cancellationToken);
        using var document = JsonDocument.Parse(body);

        if (!document.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        return files.EnumerateArray()
            .Select(item => item.GetString())
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .ToList();
    }

    public async Task<string?> GetFileContentAsync(string fileName, CancellationToken cancellationToken = default)
    {
        var body = await SendAsync("filecontent", new Dictionary<string, string> { ["filename"] = fileName }, cancellationToken);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("content", out var content) ? content.GetString() : null;
    }

    public async Task<bool> SaveFileAsync(string fileName, string content, CancellationToken cancellationToken = default)
    {
        var body = await SendAsync(
            "filesave",
            new Dictionary<string, string> { ["filename"] = fileName, ["content"] = content },
            cancellationToken);
        return IsStatusOk(body);
    }

    public async Task<bool> CreateFileAsync(string fileName, CancellationToken cancellationToken = default)
    {
        var body = await SendAsync("filecreate", new Dictionary<string, string> { ["filename"] = fileName }, cancellationToken);
        return IsStatusOk(body);
    }

    public async Task<bool> RemoveFileAsync(string fileName, CancellationToken cancellationToken = default)
    {
        var body = await SendAsync("fileremove", new Dictionary<string, string> { ["filename"] = fileName }, cancellationToken);
        return IsStatusOk(body);
    }

    // ---------- служба ----------

    /// <summary>start | stop | restart | upgrade. Возвращает строки вывода панели.</summary>
    public async Task<string> ServiceActionAsync(string action, CancellationToken cancellationToken = default)
    {
        var body = await SendAsync(action, null, cancellationToken);
        return string.Join("\n", ReadOutput(body));
    }

    public async Task<string> UpgradeAsync(CancellationToken cancellationToken = default)
    {
        var body = await SendAsync("upgrade", null, cancellationToken);
        return string.Join("\n", ReadOutput(body));
    }

    private static bool IsStatusOk(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("status", out var status)
                   && status.ValueKind == JsonValueKind.Number
                   && status.GetInt32() == 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static IReadOnlyList<string> ReadOutput(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
                return output.EnumerateArray().Select(item => item.GetString() ?? "").ToList();
            if (document.RootElement.TryGetProperty("error", out var error))
                return new[] { error.GetString() ?? "ошибка панели" };
        }
        catch (JsonException)
        {
            // панель может вернуть не-JSON (например HTML-ошибку PHP)
        }

        return new[] { body };
    }

    public void Dispose() => _http.Dispose();
}
