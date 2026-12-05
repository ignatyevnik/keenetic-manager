using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Keenetic.Core;

public sealed record DiskRow(string Name, string FsType, string TotalGb, string UsedGb, string FreeGb);

public sealed record DeviceRow(string Hostname, string Ip, string Mac, string Interface);

public sealed record DnsServerRow(string Address, string Sni);

public sealed record WifiInfo(string Ssid, string State, bool IsUp);

public sealed record FirmwareInfo(string Title, string Release);

public sealed record FirmwareCheckResult(bool HasUpdate, string CurrentVersion, string NewVersion, string Log);

/// <summary>
/// Фасад над RciClient / SSH / пакетными менеджерами / nfqws / веб-панелью.
/// GUI и CLI работают через него, чтобы не дублировать разбор JSON и команды.
/// </summary>
public sealed class KeeneticService : IDisposable
{
    private readonly AppSettings _settings;
    private RciClient? _rci;
    private NfqwsWebClient? _web;
    private string _webUrl = "";
    private IPackageManager? _packages;
    private NfqwsInstallation? _installation;

    public KeeneticService(AppSettings settings) => _settings = settings;

    public AppSettings Settings => _settings;

    public SshOptions Ssh => new()
    {
        Host = _settings.EffectiveSshHost,
        Port = _settings.SshPort,
        User = _settings.EffectiveSshUser,
        Password = _settings.SshPass,
        CommandTimeout = _settings.CommandTimeout,
    };

    public bool HasSsh => !string.IsNullOrWhiteSpace(_settings.EffectiveSshHost)
                          && !string.IsNullOrEmpty(_settings.SshPass);

    public bool HasWebPanel => !string.IsNullOrWhiteSpace(_settings.NfqwsWebUrl);

    private RciClient Rci => _rci ??= new RciClient(_settings);

    public NfqwsWebClient Web
    {
        get
        {
            if (_web is not null && _webUrl == _settings.NfqwsWebUrl) return _web;
            _web?.Dispose();
            _web = new NfqwsWebClient(_settings);
            _webUrl = _settings.NfqwsWebUrl;
            return _web;
        }
    }

    public NfqwsInstallation? Installation => _installation;

    /// <summary>Сбросить кеш клиентов после смены настроек.</summary>
    public void Invalidate()
    {
        _rci?.Dispose();
        _web?.Dispose();
        _rci = null;
        _web = null;
        _webUrl = "";
        _packages = null;
        _installation = null;
    }

    // ================= RCI =================

    public Task<bool> AuthenticateAsync(CancellationToken cancellationToken = default) =>
        Rci.AuthenticateAsync(cancellationToken);

    public Task<SystemSnapshot?> GetSystemAsync(CancellationToken cancellationToken = default) =>
        Rci.GetSystemAsync(cancellationToken);

    public Task<string> ParseAsync(string command, CancellationToken cancellationToken = default) =>
        Rci.ParseAsync(command, cancellationToken);

    public async Task<string> RebootAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await Rci.ParseAsync("system reboot", cancellationToken);
        }
        catch (KeeneticException)
        {
            // роутер обрывает соединение при перезагрузке — это ожидаемо
        }
        return "Команда перезагрузки отправлена.";
    }

    public static string GetLocalIpAddress()
    {
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                if (adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))
                    continue;

                foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork
                        && !address.Address.ToString().StartsWith("169.254", StringComparison.Ordinal))
                        return address.Address.ToString();
                }
            }
        }
        catch
        {
            // игнорируем
        }

        return "не определен";
    }

    // ================= SSH =================

    public async Task<string?> ProbeSshAsync(CancellationToken cancellationToken = default)
    {
        if (!HasSsh) return "Не заданы SSH-хост и пароль (панель «Подключение»).";

        var probe = await SshShell.RunAsync(Ssh, "echo ok", TimeSpan.FromSeconds(20), cancellationToken);
        return probe.Ok ? null : $"SSH {Ssh.Describe()}: {probe.Error.Trim()}";
    }

    public async Task<IPackageManager?> GetPackageManagerAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        if (_packages is not null && !refresh) return _packages;
        if (!HasSsh) return null;

        _packages = await PackageManagers.DetectAsync(Ssh, cancellationToken: cancellationToken);
        return _packages;
    }

    public async Task<IReadOnlyList<PackageUpdate>> GetPackageUpdatesAsync(bool refreshIndex = true, CancellationToken cancellationToken = default)
    {
        var packages = await GetPackageManagerAsync(cancellationToken: cancellationToken)
                       ?? throw new KeeneticException("на роутере не найден opkg/apk");

        if (refreshIndex)
            await packages.UpdateIndexAsync(cancellationToken);

        return await packages.ListUpgradableAsync(null, cancellationToken);
    }

    public async Task<string> UpgradePackagesAsync(
        IReadOnlyList<string> packages,
        CancellationToken cancellationToken = default)
    {
        var manager = await GetPackageManagerAsync(cancellationToken: cancellationToken)
                      ?? throw new KeeneticException("на роутере не найден opkg/apk");

        var result = await manager.UpgradeAsync(packages, cancellationToken);
        return result.Combined;
    }

    public async Task<NfqwsInstallation?> DetectNfqwsAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        if (_installation is not null && !refresh) return _installation;
        if (!HasSsh) return null;

        var packages = await GetPackageManagerAsync(cancellationToken: cancellationToken);
        _installation = await new NfqwsManager(Ssh, packages, _settings).DetectAsync(cancellationToken);
        return _installation;
    }

    public async Task<NfqwsStatus> GetNfqwsStatusAsync(CancellationToken cancellationToken = default)
    {
        var installation = await DetectNfqwsAsync(cancellationToken: cancellationToken)
                           ?? throw new KeeneticException("NFQWS не найден на роутере (нет init-скрипта S51nfqws2/S51nfqws)");

        var packages = await GetPackageManagerAsync(cancellationToken: cancellationToken);
        return await new NfqwsManager(Ssh, packages, _settings).GetStatusAsync(installation, cancellationToken);
    }

    public async Task<NfqwsUpdateReport> CheckNfqwsUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var installation = await DetectNfqwsAsync(refresh: true, cancellationToken: cancellationToken)
                           ?? throw new KeeneticException("NFQWS не найден на роутере");

        var packages = await GetPackageManagerAsync(cancellationToken: cancellationToken)
                       ?? throw new KeeneticException("на роутере не найден opkg/apk");

        return await new NfqwsManager(Ssh, packages, _settings).CheckUpdatesAsync(installation, cancellationToken);
    }

    public async Task<string> InstallNfqwsUpdatesAsync(
        IReadOnlyList<PackageUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        var installation = await DetectNfqwsAsync(cancellationToken: cancellationToken)
                           ?? throw new KeeneticException("NFQWS не найден на роутере");

        var packages = await GetPackageManagerAsync(cancellationToken: cancellationToken)
                       ?? throw new KeeneticException("на роутере не найден opkg/apk");

        var result = await new NfqwsManager(Ssh, packages, _settings).InstallUpdatesAsync(installation, updates, cancellationToken);
        return result.Combined;
    }

    /// <summary>Догружает на роутер списки ipset, на которые ссылается конфиг стратегии.</summary>
    public async Task<int> EnsureStrategyListsAsync(string configText, CancellationToken cancellationToken = default)
    {
        if (!HasWebPanel) return 0;

        var web = Web;
        var existing = await web.GetFileNamesAsync(cancellationToken: cancellationToken);
        var installed = 0;

        foreach (var name in StrategyResources.ReferencedLists(configText))
        {
            if (existing.Contains(name, StringComparer.Ordinal)) continue;
            var content = StrategyResources.ReadList(name);
            if (content is null) continue;
            if (await web.SaveFileAsync(name, content, cancellationToken)) installed++;
        }

        return installed;
    }

    public async Task<string> NfqwsActionAsync(string action, CancellationToken cancellationToken = default)
    {
        var installation = await DetectNfqwsAsync(cancellationToken: cancellationToken)
                           ?? throw new KeeneticException("NFQWS не найден на роутере");

        var packages = await GetPackageManagerAsync(cancellationToken: cancellationToken);
        var manager = new NfqwsManager(Ssh, packages, _settings);

        var result = action switch
        {
            "start" => await manager.StartAsync(installation, cancellationToken),
            "stop" => await manager.StopAsync(installation, cancellationToken),
            _ => await manager.RestartAsync(installation, cancellationToken),
        };

        return result.Combined;
    }

    // ================= устройства / диски / DNS =================

    public async Task<IReadOnlyList<DeviceRow>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        var rows = new List<DeviceRow>();
        var json = await SafeGetJsonAsync("rci/show/ip/hotspot", "show ip hotspot", cancellationToken);
        if (json is null) return rows;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = Unwrap(document);
            if (!root.TryGetProperty("host", out var hosts) || hosts.ValueKind != JsonValueKind.Array)
                return rows;

            foreach (var item in hosts.EnumerateArray())
            {
                var mac = ReadString(item, "mac");
                var ip = ReadString(item, "ip");
                var hostname = ReadString(item, "hostname") ?? ReadString(item, "name") ?? "";
                var interfaceName = "";

                if (item.TryGetProperty("interface", out var iface) && iface.ValueKind == JsonValueKind.Object)
                {
                    interfaceName = ReadString(iface, "name") ?? "";
                    var description = ReadString(iface, "description");
                    if (!string.IsNullOrEmpty(description)) interfaceName += $" ({description})";
                }

                rows.Add(new DeviceRow(
                    string.IsNullOrEmpty(hostname) ? "Неизвестное устройство" : hostname,
                    ip ?? "",
                    mac ?? "",
                    interfaceName));
            }
        }
        catch (JsonException)
        {
            // некорректный ответ — пустой список
        }

        return rows;
    }

    public async Task<IReadOnlyList<DiskRow>> GetDisksAsync(CancellationToken cancellationToken = default)
    {
        var rows = new List<DiskRow>();

        if (HasSsh)
        {
            var df = await SshShell.RunAsync(Ssh, "df -m /opt 2>/dev/null | tail -n 1", TimeSpan.FromSeconds(30), cancellationToken);
            var line = df.Output.Trim();
            if (line.Length > 0)
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4
                    && long.TryParse(parts[1], out var totalMb)
                    && long.TryParse(parts[2], out var usedMb)
                    && long.TryParse(parts[3], out var freeMb))
                {
                    rows.Add(new DiskRow(
                        "Внутренняя память (Entware)",
                        parts[0],
                        (totalMb / 1024.0).ToString("F2"),
                        (usedMb / 1024.0).ToString("F2"),
                        (freeMb / 1024.0).ToString("F2")));
                }
            }
        }

        var json = await SafeGetJsonAsync("rci/show/media", "show media", cancellationToken);
        if (json is null) return rows;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = Unwrap(document);
            if (!root.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array)
                return rows;

            foreach (var item in media.EnumerateArray())
            {
                if (!item.TryGetProperty("size", out var sizeElement)) continue;
                if (!long.TryParse(sizeElement.GetString(), out var sizeBytes)) continue;
                long.TryParse(item.TryGetProperty("free", out var freeElement) ? freeElement.GetString() : null, out var freeBytes);

                rows.Add(new DiskRow(
                    ReadString(item, "name") ?? "",
                    ReadString(item, "system") ?? "",
                    (sizeBytes / 1024.0 / 1024 / 1024).ToString("F1"),
                    ((sizeBytes - freeBytes) / 1024.0 / 1024 / 1024).ToString("F1"),
                    (freeBytes / 1024.0 / 1024 / 1024).ToString("F1")));
            }
        }
        catch (JsonException)
        {
            // игнорируем
        }

        return rows;
    }

    public async Task<IReadOnlyList<DnsServerRow>> GetDnsServersAsync(CancellationToken cancellationToken = default)
    {
        var rows = new List<DnsServerRow>();
        var json = await SafeGetJsonAsync("rci/show/dns-proxy", "show dns-proxy", cancellationToken);
        if (json is null) return rows;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = Unwrap(document);
            if (!root.TryGetProperty("proxy-status", out var statuses) || statuses.ValueKind != JsonValueKind.Array)
                return rows;

            foreach (var status in statuses.EnumerateArray())
            {
                if (!status.TryGetProperty("proxy-tls", out var tls)) continue;
                if (!tls.TryGetProperty("server-tls", out var servers) || servers.ValueKind != JsonValueKind.Array) continue;

                foreach (var server in servers.EnumerateArray())
                {
                    rows.Add(new DnsServerRow(
                        ReadString(server, "address") ?? "?",
                        ReadString(server, "sni") ?? ""));
                }
            }
        }
        catch (JsonException)
        {
            // игнорируем
        }

        return rows;
    }

    public async Task<string> ApplyDnsAsync(string protocol, string upstream, string? sni, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(upstream))
            throw new KeeneticException("укажите upstream");

        var command = protocol == "doh"
            ? $"dns-proxy https upstream {upstream.Trim()}"
            : string.IsNullOrWhiteSpace(sni)
                ? $"dns-proxy tls upstream {upstream.Trim()}"
                : $"dns-proxy tls upstream {upstream.Trim()} sni {sni.Trim()}";

        var result = await Rci.ParseAsync(command, cancellationToken);
        if (IsRciError(result)) throw new KeeneticException(result);

        await Rci.ParseAsync("system configuration save", cancellationToken);
        return "Сохранено.";
    }

    // ================= Wi-Fi =================

    public async Task<WifiInfo?> GetWifiInfoAsync(string master, CancellationToken cancellationToken = default)
    {
        var json = await Rci.GetJsonAsync("rci/show/interface", cancellationToken);
        if (json is null) return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty($"{master}/AccessPoint0", out var accessPoint))
                return null;

            var ssid = ReadString(accessPoint, "ssid") ?? "";
            var state = ReadString(accessPoint, "state") ?? "down";
            return new WifiInfo(ssid, state, state == "up");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<string> ApplyWifiSettingsAsync(string master, string ssid, string? password, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ssid))
            throw new KeeneticException("имя сети не может быть пустым");
        if (!string.IsNullOrEmpty(password) && password.Length < 8)
            throw new KeeneticException("пароль должен быть не менее 8 символов");
        if (!string.IsNullOrEmpty(password) && password.Length > 63)
            throw new KeeneticException("пароль должен быть не длиннее 63 символов");

        var ssidResult = await Rci.ParseAsync($"interface {master}/AccessPoint0 ssid {EscapeCli(ssid)}", cancellationToken);
        if (IsRciError(ssidResult))
            throw new KeeneticException("ошибка смены SSID: " + ssidResult);

        if (!string.IsNullOrEmpty(password))
        {
            var pskResult = await Rci.ParseAsync($"interface {master}/AccessPoint0 encryption wpa2 psk {EscapeCli(password)}", cancellationToken);
            if (IsRciError(pskResult))
                throw new KeeneticException("SSID изменён, но пароль не применён: " + pskResult);
        }

        await Rci.ParseAsync("system configuration save", cancellationToken);
        return "Настройки сохранены.";
    }

    public async Task<string> ToggleWifiAsync(string master, CancellationToken cancellationToken = default)
    {
        var info = await GetWifiInfoAsync(master, cancellationToken)
                   ?? throw new KeeneticException("не удалось прочитать состояние Wi-Fi");

        var command = info.IsUp
            ? $"no interface {master}/AccessPoint0 up"
            : $"interface {master}/AccessPoint0 up";

        var result = await Rci.ParseAsync(command, cancellationToken);
        if (IsRciError(result)) throw new KeeneticException(result);

        await Rci.ParseAsync("system configuration save", cancellationToken);
        return info.IsUp ? "Wi-Fi выключен." : "Wi-Fi включён.";
    }

    // ================= прошивка =================

    public async Task<FirmwareInfo?> GetFirmwareInfoAsync(CancellationToken cancellationToken = default)
    {
        var json = await Rci.GetJsonAsync("rci/show/version", cancellationToken);
        if (json is null) return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            return new FirmwareInfo(
                ReadString(document.RootElement, "title") ?? "KeeneticOS",
                ReadString(document.RootElement, "release") ?? "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<FirmwareCheckResult> CheckFirmwareAsync(string channel, CancellationToken cancellationToken = default)
    {
        var log = new StringBuilder();
        var payload = JsonSerializer.Serialize(new { sandbox = channel });

        var first = await Rci.PostJsonAsync("rci/components/list", payload, cancellationToken);
        log.AppendLine("POST rci/components/list: " + Shorten(first));

        string? finalJson = null;
        if (!string.IsNullOrWhiteSpace(first) && !first.Contains("continued", StringComparison.OrdinalIgnoreCase))
            finalJson = first;

        for (var attempt = 1; finalJson is null && attempt <= 20; attempt++)
        {
            await Task.Delay(1000, cancellationToken);
            var poll = await Rci.GetJsonAsync("rci/components/list", cancellationToken);
            log.AppendLine($"GET #{attempt}: " + Shorten(poll));
            if (!string.IsNullOrWhiteSpace(poll) && !poll.Contains("continued", StringComparison.OrdinalIgnoreCase))
            {
                finalJson = poll;
                break;
            }
        }

        if (finalJson is null)
            throw new KeeneticException("нет ответа от сервера компонентов Keenetic");

        using var document = JsonDocument.Parse(finalJson);
        var root = document.RootElement;

        if (!root.TryGetProperty("firmware", out var firmware) || !root.TryGetProperty("local", out var local))
            throw new KeeneticException("неожиданный ответ сервера компонентов — см. лог");

        var newVersion = ReadString(firmware, "version") ?? "";
        var currentVersion = ReadString(local, "version") ?? "";
        var hasUpdate = !string.IsNullOrEmpty(newVersion)
                        && !string.Equals(newVersion, currentVersion, StringComparison.Ordinal);

        return new FirmwareCheckResult(hasUpdate, currentVersion, newVersion, log.ToString().Trim());
    }

    public async Task<string> InstallFirmwareAsync(CancellationToken cancellationToken = default)
    {
        var result = await Rci.ParseAsync("components commit", cancellationToken);
        if (IsRciError(result)) throw new KeeneticException("ошибка установки: " + result);

        return "Роутер перезагружается. Подождите 2 минуты.";
    }

    // ================= helpers =================

    private async Task<string?> SafeGetJsonAsync(string path, string fallbackCommand, CancellationToken cancellationToken)
    {
        var json = await Rci.GetJsonAsync(path, cancellationToken);
        if (json is not null) return json;

        try
        {
            return await Rci.ParseAsync(fallbackCommand, cancellationToken);
        }
        catch (KeeneticException)
        {
            return null;
        }
    }

    private static JsonElement Unwrap(JsonDocument document) =>
        document.RootElement.TryGetProperty("parse", out var parse) ? parse : document.RootElement;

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

    private static string EscapeCli(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static bool IsRciError(string response) =>
        response.Contains("\"error\"", StringComparison.OrdinalIgnoreCase)
        || response.Contains("\"status\":\"error\"", StringComparison.OrdinalIgnoreCase)
        || response.Contains("\"status\": \"error\"", StringComparison.OrdinalIgnoreCase);

    private static string Shorten(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "(пусто)";
        return value.Length <= 400 ? value : value[..400] + "…";
    }

    public void Dispose()
    {
        _rci?.Dispose();
        _web?.Dispose();
        _rci = null;
        _web = null;
    }
}
