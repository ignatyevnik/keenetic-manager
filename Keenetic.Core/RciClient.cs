using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Keenetic.Core;

public sealed class KeeneticException : Exception
{
    public KeeneticException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Снимок /rci/show/system.</summary>
public sealed record SystemSnapshot(
    string? Hostname,
    string? DomainName,
    int? CpuLoad,
    string? Memory,
    double? UptimeSeconds,
    int? Connections)
{
    public string DisplayName
    {
        get
        {
            var domain = string.IsNullOrEmpty(DomainName) || DomainName == "WORKGROUP" ? "" : "." + DomainName;
            return (Hostname ?? "unknown") + domain;
        }
    }
}

/// <summary>
/// Клиент Keenetic RCI: авторизация по X-NDM-Challenge и выполнение CLI-команд через /rci/.
/// </summary>
public sealed class RciClient : IDisposable
{
    private readonly AppSettings _settings;
    private readonly HttpClient _http;
    private bool _authenticated;

    public RciClient(AppSettings settings)
    {
        _settings = settings;

        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true,
        };

        if (settings.AllowUntrustedTls)
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;

        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    private Uri BaseUri
    {
        get
        {
            var url = _settings.BaseUrl.Trim().TrimEnd('/');
            if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;
            return new Uri(url + "/", UriKind.Absolute);
        }
    }

    public bool IsAuthenticated => _authenticated;

    /// <summary>Логин в RCI. Возвращает false, если роутер не принял учётные данные.</summary>
    public async Task<bool> AuthenticateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var authUri = new Uri(BaseUri, "auth");
            using var first = await _http.GetAsync(authUri, cancellationToken);

            if (first.StatusCode != HttpStatusCode.Unauthorized)
            {
                _authenticated = true;
                return true;
            }

            var challenge = GetHeader(first, "X-NDM-Challenge");
            var realm = GetHeader(first, "X-NDM-Realm");
            if (string.IsNullOrEmpty(challenge) || string.IsNullOrEmpty(realm))
                return false;

            var key = Sha256Hex(challenge + Md5Hex($"{_settings.Login}:{realm}:{_settings.Password}"));
            var payload = JsonSerializer.Serialize(new { login = _settings.Login, password = key });

            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(authUri, content, cancellationToken);
            _authenticated = response.IsSuccessStatusCode;
            return _authenticated;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>GET JSON из RCI, например "rci/show/system". null — если запрос не удался.</summary>
    public async Task<string?> GetJsonAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        if (!_authenticated && !await AuthenticateAsync(cancellationToken))
            return null;

        var body = await GetOnceAsync(relativePath, cancellationToken);
        if (body is not null) return body;

        if (await AuthenticateAsync(cancellationToken))
            return await GetOnceAsync(relativePath, cancellationToken);

        return null;
    }

    private async Task<string?> GetOnceAsync(string relativePath, CancellationToken cancellationToken)
    {
        try
        {
            var uri = new Uri(BaseUri, relativePath.TrimStart('/'));
            using var response = await _http.GetAsync(uri, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Выполнить CLI-команду роутера через /rci/ (parse). Бросает KeeneticException при сетевой ошибке.</summary>
    public async Task<string> ParseAsync(string command, CancellationToken cancellationToken = default)
    {
        if (!_authenticated && !await AuthenticateAsync(cancellationToken))
            throw new KeeneticException("Не удалось авторизоваться в RCI (проверьте BaseUrl, логин и пароль).");

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { parse = command });
                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync(new Uri(BaseUri, "rci/"), content, cancellationToken);

                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    if (!await AuthenticateAsync(cancellationToken))
                        throw new KeeneticException("Сессия RCI истекла, повторная авторизация не удалась.");
                    continue;
                }

                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new KeeneticException($"RCI недоступен ({BaseUri}): {ex.Message}", ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new KeeneticException($"RCI не ответил за 30 секунд ({BaseUri}).", ex);
            }
        }
    }

    /// <summary>POST JSON в произвольный RCI-эндпоинт (например rci/components/list).</summary>
    public async Task<string> PostJsonAsync(string relativePath, string json, CancellationToken cancellationToken = default)
    {
        if (!_authenticated && !await AuthenticateAsync(cancellationToken))
            throw new KeeneticException("Не удалось авторизоваться в RCI (проверьте BaseUrl, логин и пароль).");

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync(new Uri(BaseUri, relativePath.TrimStart('/')), content, cancellationToken);

                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    if (!await AuthenticateAsync(cancellationToken))
                        throw new KeeneticException("Сессия RCI истекла, повторная авторизация не удалась.");
                    continue;
                }

                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new KeeneticException($"RCI недоступен ({BaseUri}): {ex.Message}", ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new KeeneticException($"RCI не ответил за 30 секунд ({BaseUri}).", ex);
            }
        }
    }

    public async Task<SystemSnapshot?> GetSystemAsync(CancellationToken cancellationToken = default)
    {
        var json = await GetJsonAsync("rci/show/system", cancellationToken);
        if (json is null) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return new SystemSnapshot(
                ReadString(root, "hostname"),
                ReadString(root, "domainname"),
                ReadInt(root, "cpuload"),
                ReadString(root, "memory"),
                ReadDouble(root, "uptime"),
                ReadInt(root, "conntotal"));
        }
        catch
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();

    // ---------- helpers ----------

    private static string? GetHeader(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values)) return values.FirstOrDefault();
        if (response.Content.Headers.TryGetValues(name, out var contentValues)) return contentValues.FirstOrDefault();
        return null;
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static int? ReadInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static double? ReadDouble(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static string Md5Hex(string input) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

    private static string Sha256Hex(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
}
