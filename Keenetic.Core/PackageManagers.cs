using System.Text;
using System.Text.RegularExpressions;

namespace Keenetic.Core;

public enum PackageManagerKind
{
    Unknown,
    Opkg,
    Apk,
}

/// <summary>Одно доступное обновление пакета.</summary>
public sealed record PackageUpdate(string Package, string Current, string Available)
{
    public override string ToString() => $"{Package}: {Current} \u2192 {Available}";
}

public interface IPackageManager
{
    PackageManagerKind Kind { get; }

    /// <summary>Имя бинарника: "opkg" или "apk".</summary>
    string Command { get; }

    Task<SshResult> UpdateIndexAsync(CancellationToken cancellationToken = default);

    /// <summary>Список обновляемых пакетов. only == null — все.</summary>
    Task<IReadOnlyList<PackageUpdate>> ListUpgradableAsync(
        IReadOnlyCollection<string>? only = null,
        CancellationToken cancellationToken = default);

    Task<SshResult> UpgradeAsync(IReadOnlyCollection<string> packages, CancellationToken cancellationToken = default);

    Task<string?> InstalledVersionAsync(string package, CancellationToken cancellationToken = default);

    Task<bool> IsInstalledAsync(string package, CancellationToken cancellationToken = default);
}

public static class PackageManagers
{
    /// <summary>
    /// Определяет пакетный менеджер на роутере: Entware/OpenWrt ≤ 24 — opkg, OpenWrt ≥ 25 — apk.
    /// </summary>
    public static async Task<IPackageManager?> DetectAsync(
        SshOptions ssh,
        PackageManagerKind? prefer = null,
        CancellationToken cancellationToken = default)
    {
        var probe = await SshShell.RunAsync(
            ssh,
            "command -v opkg >/dev/null 2>&1 && echo opkg; command -v apk >/dev/null 2>&1 && echo apk",
            TimeSpan.FromSeconds(30),
            cancellationToken);

        var found = probe.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        var kind = prefer ?? (found.Contains("opkg") ? PackageManagerKind.Opkg
            : found.Contains("apk") ? PackageManagerKind.Apk
            : PackageManagerKind.Unknown);

        return kind switch
        {
            PackageManagerKind.Opkg => new OpkgPackageManager(ssh),
            PackageManagerKind.Apk => new ApkPackageManager(ssh),
            _ => null,
        };
    }

    internal static string Quote(string value) => SshShell.Quote(value);
}

/// <summary>opkg (Entware, OpenWrt до 24.10).</summary>
internal sealed class OpkgPackageManager : IPackageManager
{
    private readonly SshOptions _ssh;

    public OpkgPackageManager(SshOptions ssh) => _ssh = ssh;

    public PackageManagerKind Kind => PackageManagerKind.Opkg;
    public string Command => "opkg";

    public Task<SshResult> UpdateIndexAsync(CancellationToken cancellationToken = default) =>
        SshShell.RunAsync(_ssh, "opkg update", TimeSpan.FromMinutes(3), cancellationToken);

    public async Task<IReadOnlyList<PackageUpdate>> ListUpgradableAsync(
        IReadOnlyCollection<string>? only = null,
        CancellationToken cancellationToken = default)
    {
        var result = await SshShell.RunAsync(_ssh, "opkg list-upgradable", TimeSpan.FromMinutes(2), cancellationToken);
        var updates = new List<PackageUpdate>();

        // Формат opkg-lede: "<package> - <installed> - <available>" (пробел-дефис-пробел).
        foreach (var rawLine in result.Output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var parts = line.Split(new[] { " - " }, StringSplitOptions.None);
            if (parts.Length < 3) continue;

            var name = parts[0].Trim();
            if (name.Length == 0) continue;
            if (only is not null && !only.Contains(name)) continue;

            var current = parts.Length == 3
                ? parts[1].Trim()
                : string.Join(" - ", parts.Skip(1).Take(parts.Length - 2)).Trim();
            var available = parts[^1].Trim();

            updates.Add(new PackageUpdate(name, current, available));
        }

        return updates;
    }

    public Task<SshResult> UpgradeAsync(
        IReadOnlyCollection<string> packages,
        CancellationToken cancellationToken = default)
    {
        if (packages.Count == 0) return Task.FromResult(new SshResult("", "", 0));

        var list = string.Join(" ", packages.Select(PackageManagers.Quote));
        return SshShell.RunAsync(
            _ssh,
            $"opkg update && opkg upgrade {list}",
            TimeSpan.FromMinutes(10),
            cancellationToken);
    }

    public async Task<string?> InstalledVersionAsync(string package, CancellationToken cancellationToken = default)
    {
        var result = await SshShell.RunAsync(
            _ssh,
            "opkg status " + PackageManagers.Quote(package) + " 2>/dev/null | awk -F': ' '/^Version:/ {print $2}'",
            TimeSpan.FromSeconds(30),
            cancellationToken);

        var version = result.Output.Trim();
        return version.Length > 0 ? version : null;
    }

    public async Task<bool> IsInstalledAsync(string package, CancellationToken cancellationToken = default) =>
        await InstalledVersionAsync(package, cancellationToken) is not null;
}

/// <summary>apk (OpenWrt 25 / Alpine).</summary>
internal sealed class ApkPackageManager : IPackageManager
{
    private static readonly Regex SimulateUpgradeRegex = new(
        @"Upgrading\s+(?<name>\S+)\s+\((?<old>\S+)\s*->\s*(?<new>\S+)\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly SshOptions _ssh;

    public ApkPackageManager(SshOptions ssh) => _ssh = ssh;

    public PackageManagerKind Kind => PackageManagerKind.Apk;
    public string Command => "apk";

    public Task<SshResult> UpdateIndexAsync(CancellationToken cancellationToken = default) =>
        SshShell.RunAsync(_ssh, "apk update", TimeSpan.FromMinutes(3), cancellationToken);

    public async Task<IReadOnlyList<PackageUpdate>> ListUpgradableAsync(
        IReadOnlyCollection<string>? only = null,
        CancellationToken cancellationToken = default)
    {
        var arguments = only is { Count: > 0 }
            ? " " + string.Join(" ", only.Select(PackageManagers.Quote))
            : string.Empty;

        var result = await SshShell.RunAsync(
            _ssh,
            $"apk --simulate -U upgrade{arguments}",
            TimeSpan.FromMinutes(3),
            cancellationToken);

        var updates = new List<PackageUpdate>();
        foreach (Match match in SimulateUpgradeRegex.Matches(result.Output))
        {
            var name = match.Groups["name"].Value;
            if (only is not null && only.Count > 0 && !only.Contains(name)) continue;
            updates.Add(new PackageUpdate(name, match.Groups["old"].Value, match.Groups["new"].Value));
        }

        return updates;
    }

    public Task<SshResult> UpgradeAsync(
        IReadOnlyCollection<string> packages,
        CancellationToken cancellationToken = default)
    {
        if (packages.Count == 0) return Task.FromResult(new SshResult("", "", 0));

        var list = string.Join(" ", packages.Select(PackageManagers.Quote));
        return SshShell.RunAsync(_ssh, $"apk -U upgrade {list}", TimeSpan.FromMinutes(10), cancellationToken);
    }

    public async Task<string?> InstalledVersionAsync(string package, CancellationToken cancellationToken = default)
    {
        var result = await SshShell.RunAsync(
            _ssh,
            $"apk list --installed {PackageManagers.Quote(package)} 2>/dev/null | head -n 1",
            TimeSpan.FromSeconds(30),
            cancellationToken);

        var line = result.Output.Trim();
        if (line.Length == 0) return null;

        // apk list печатает "nfqws2-keenetic-0.1.4-r1 <arch> {...} [installed]"
        var token = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (token is null) return null;

        var prefix = package + "-";
        return token.StartsWith(prefix, StringComparison.Ordinal) ? token[prefix.Length..] : null;
    }

    public async Task<bool> IsInstalledAsync(string package, CancellationToken cancellationToken = default)
    {
        var result = await SshShell.RunAsync(
            _ssh,
            $"apk info -e {PackageManagers.Quote(package)} >/dev/null 2>&1 && echo yes",
            TimeSpan.FromSeconds(30),
            cancellationToken);

        return result.Output.Contains("yes", StringComparison.Ordinal);
    }
}
