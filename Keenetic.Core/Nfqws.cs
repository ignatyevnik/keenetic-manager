using System.Text;

namespace Keenetic.Core;

/// <summary>Установленный NFQWS: init-скрипт и opkg-пакет.</summary>
public sealed record NfqwsInstallation(string InitScript, string Package, bool IsV2)
{
    public string DisplayName => IsV2 ? "nfqws2" : "nfqws";

    public static NfqwsInstallation DefaultV2 { get; } =
        new("/opt/etc/init.d/S51nfqws2", "nfqws2-keenetic", true);
}

public enum NfqwsServiceState
{
    Unknown,
    Running,
    Stopped,
    NotInstalled,
}

public sealed record NfqwsStatus(NfqwsServiceState State, string? Version, string Output)
{
    public string StateText => State switch
    {
        NfqwsServiceState.Running => "работает",
        NfqwsServiceState.Stopped => "остановлен",
        NfqwsServiceState.NotInstalled => "не установлен",
        _ => "неизвестно",
    };
}

public sealed record NfqwsUpdateReport(NfqwsInstallation? Installation, IReadOnlyList<PackageUpdate> Updates, string Log)
{
    public bool HasUpdates => Updates.Count > 0;
}

/// <summary>
/// Управление службой nfqws/nfqws2 и обновление пакетов nfqws2-keenetic + nfqws-keenetic-web через SSH.
/// </summary>
public sealed class NfqwsManager
{
    private readonly SshOptions _ssh;
    private readonly IPackageManager? _packages;
    private readonly AppSettings _settings;

    public NfqwsManager(SshOptions ssh, IPackageManager? packages, AppSettings settings)
    {
        _ssh = ssh;
        _packages = packages;
        _settings = settings;
    }

    /// <summary>Ищет init-скрипт и пакет. null — NFQWS на роутере не найден.</summary>
    public async Task<NfqwsInstallation?> DetectAsync(CancellationToken cancellationToken = default)
    {
        var script = await DetectInitScriptAsync(cancellationToken);
        var package = await DetectPackageAsync(cancellationToken);

        if (script is null && package is null)
            return null;

        var isV2 = (package?.Contains("nfqws2", StringComparison.Ordinal) ?? false)
                   || (script?.Contains("S51nfqws2", StringComparison.Ordinal) ?? false);

        return new NfqwsInstallation(
            script ?? (isV2 ? "/opt/etc/init.d/S51nfqws2" : "/opt/etc/init.d/S51nfqws"),
            package ?? (isV2 ? "nfqws2-keenetic" : "nfqws-keenetic"),
            isV2);
    }

    private async Task<string?> DetectInitScriptAsync(CancellationToken cancellationToken)
    {
        const string command =
            "if [ -x /opt/etc/init.d/S51nfqws2 ]; then echo S51nfqws2; " +
            "elif [ -x /opt/etc/init.d/S51nfqws ]; then echo S51nfqws; fi";

        var result = await SshShell.RunAsync(_ssh, command, TimeSpan.FromSeconds(30), cancellationToken);
        var name = result.Output.Trim();
        return name is "S51nfqws2" or "S51nfqws" ? "/opt/etc/init.d/" + name : null;
    }

    private async Task<string?> DetectPackageAsync(CancellationToken cancellationToken)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_settings.NfqwsPackage)) candidates.Add(_settings.NfqwsPackage.Trim());
        candidates.Add("nfqws2-keenetic");
        candidates.Add("nfqws-keenetic");
        candidates.Add("nfqws-keenetic-web");

        if (_packages is not null)
        {
            foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
            {
                if (await _packages.IsInstalledAsync(candidate, cancellationToken))
                    return candidate;
            }
            return null;
        }

        // пакетного менеджера нет — пробуем opkg напрямую
        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            var probe = await SshShell.RunAsync(
                _ssh,
                "opkg status " + SshShell.Quote(candidate) + " 2>/dev/null | grep -q '^Version:' && echo yes",
                TimeSpan.FromSeconds(30),
                cancellationToken);
            if (probe.Output.Contains("yes", StringComparison.Ordinal)) return candidate;
        }

        return null;
    }

    public async Task<NfqwsStatus> GetStatusAsync(NfqwsInstallation installation, CancellationToken cancellationToken = default)
    {
        var command =
            $"if [ -x {SshShell.Quote(installation.InitScript)} ]; " +
            $"then {SshShell.Quote(installation.InitScript)} status; else echo 'not installed'; fi";

        var result = await SshShell.RunAsync(_ssh, command, TimeSpan.FromSeconds(30), cancellationToken);
        var output = result.Combined;

        NfqwsServiceState state;
        if (output.Contains("is running", StringComparison.OrdinalIgnoreCase))
            state = NfqwsServiceState.Running;
        else if (output.Contains("not installed", StringComparison.OrdinalIgnoreCase))
            state = NfqwsServiceState.NotInstalled;
        else if (output.Contains("is stopped", StringComparison.OrdinalIgnoreCase)
                 || output.Contains("stopped", StringComparison.OrdinalIgnoreCase))
            state = NfqwsServiceState.Stopped;
        else
            state = NfqwsServiceState.Unknown;

        string? version = null;
        if (_packages is not null)
            version = await _packages.InstalledVersionAsync(installation.Package, cancellationToken);

        return new NfqwsStatus(state, version, output);
    }

    public Task<SshResult> StartAsync(NfqwsInstallation installation, CancellationToken cancellationToken = default) =>
        RunScriptAsync(installation, "start", cancellationToken);

    public Task<SshResult> StopAsync(NfqwsInstallation installation, CancellationToken cancellationToken = default) =>
        RunScriptAsync(installation, "stop", cancellationToken);

    public Task<SshResult> RestartAsync(NfqwsInstallation installation, CancellationToken cancellationToken = default) =>
        RunScriptAsync(installation, "restart", cancellationToken);

    private Task<SshResult> RunScriptAsync(NfqwsInstallation installation, string action, CancellationToken cancellationToken) =>
        SshShell.RunAsync(
            _ssh,
            $"if [ -x {SshShell.Quote(installation.InitScript)} ]; then {SshShell.Quote(installation.InitScript)} {action}; " +
            "else echo 'init-скрипт не найден'; exit 127; fi",
            TimeSpan.FromMinutes(2),
            cancellationToken);

    /// <summary>Проверка обновлений: opkg update + list-upgradable по nfqws и веб-панели.</summary>
    public async Task<NfqwsUpdateReport> CheckUpdatesAsync(NfqwsInstallation installation, CancellationToken cancellationToken = default)
    {
        if (_packages is null)
            return new NfqwsUpdateReport(installation, Array.Empty<PackageUpdate>(), "Пакетный менеджер (opkg/apk) не найден.");

        var log = new StringBuilder();
        var targets = await ResolveTargetsAsync(installation, cancellationToken);
        log.AppendLine($"Пакеты: {string.Join(", ", targets)}");

        var index = await _packages.UpdateIndexAsync(cancellationToken);
        log.AppendLine("opkg update: " + (index.Ok ? "ok" : $"ошибка ({index.ExitCode})"));
        if (index.Combined.Length > 0) log.AppendLine(index.Combined);

        var all = await _packages.ListUpgradableAsync(null, cancellationToken);
        var relevant = all.Where(u => targets.Contains(u.Package, StringComparer.Ordinal)).ToList();

        return new NfqwsUpdateReport(installation, relevant, log.ToString().TrimEnd());
    }

    /// <summary>Установка обновлений и перезапуск службы. Возвращает лог.</summary>
    public async Task<SshResult> InstallUpdatesAsync(
        NfqwsInstallation installation,
        IReadOnlyCollection<PackageUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        if (_packages is null)
            return SshResult.Failure("Пакетный менеджер (opkg/apk) не найден.");

        var packages = updates.Select(u => u.Package).Distinct(StringComparer.Ordinal).ToList();
        if (packages.Count == 0)
            return new SshResult("Обновлять нечего.", "", 0);

        var log = new StringBuilder();
        var upgrade = await _packages.UpgradeAsync(packages, cancellationToken);
        log.AppendLine(upgrade.Combined);
        if (!upgrade.Ok)
            log.AppendLine($"opkg upgrade завершился с кодом {upgrade.ExitCode}.");

        var restart = await RestartAsync(installation, cancellationToken);
        log.AppendLine(restart.Combined);

        return new SshResult(log.ToString().Trim(), "", upgrade.Ok ? 0 : upgrade.ExitCode);
    }

    private async Task<List<string>> ResolveTargetsAsync(NfqwsInstallation installation, CancellationToken cancellationToken)
    {
        var targets = new List<string> { installation.Package };
        var web = _settings.NfqwsWebPackage;
        if (!string.IsNullOrWhiteSpace(web) && _packages is not null
            && await _packages.IsInstalledAsync(web.Trim(), cancellationToken))
        {
            targets.Add(web.Trim());
        }
        return targets;
    }
}
