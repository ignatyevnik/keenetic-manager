using System.Text;
using System.Text.Json;
using Keenetic.Core;

namespace Keenetic.Cli;

internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitError = 1;
    private const int ExitUsage = 2;
    private const int ExitUpdatesAvailable = 3;

    private static readonly JsonSerializerOptions JsonOutput = new() { WriteIndented = true };

    private static async Task<int> Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { /* ignored */ }

        try
        {
            return await RunAsync(args);
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine("Ошибка: " + ex.Message);
            Console.Error.WriteLine();
            PrintHelp();
            return ExitUsage;
        }
        catch (KeeneticException ex)
        {
            Console.Error.WriteLine("Ошибка: " + ex.Message);
            return ExitError;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Непредвиденная ошибка: " + ex.Message);
            return ExitError;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        var options = Parse(args);

        if (options.Version)
        {
            Console.WriteLine("keenetic-cli " + (typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"));
            return ExitOk;
        }

        if (options.Help || options.Args.Count == 0)
        {
            PrintHelp();
            return options.Help ? ExitOk : ExitUsage;
        }

        var command = options.Args[0].ToLowerInvariant();
        var rest = options.Args.Skip(1).ToList();

        return command switch
        {
            "info" => await InfoAsync(options),
            "check" => await CheckAsync(options),
            "update" => await UpdateAsync(options),
            "nfqws" => await NfqwsAsync(options, rest),
            "packages" or "pkg" => await PackagesAsync(options, rest),
            "config" => ConfigAsync(options, rest),
            "help" => Help(),
            _ => throw new CliUsageException($"неизвестная команда «{command}»"),
        };
    }

    private static int Help()
    {
        PrintHelp();
        return ExitOk;
    }

    // ================= IS COMMANDS =================

    private static async Task<int> InfoAsync(Options options)
    {
        var settings = options.Settings;
        var hasRci = false;
        SystemSnapshot? snapshot = null;

        if (!string.IsNullOrWhiteSpace(settings.BaseUrl))
        {
            using var rci = new RciClient(settings);
            hasRci = await rci.AuthenticateAsync();
            if (hasRci) snapshot = await rci.GetSystemAsync();
        }

        string? sshError = null;
        IPackageManager? packages = null;
        NfqwsInstallation? installation = null;
        NfqwsStatus? status = null;

        try
        {
            var ssh = BuildSsh(options);
            var probe = await SshShell.RunAsync(ssh, "echo ok", TimeSpan.FromSeconds(20));
            if (!probe.Ok)
            {
                sshError = $"SSH {ssh.Describe()}: {probe.Error.Trim()}";
            }
            else
            {
                packages = await PackageManagers.DetectAsync(ssh, options.PackageManager);
                if (packages is null)
                {
                    sshError = "opkg/apk на роутере не найден";
                }
                else
                {
                    var manager = new NfqwsManager(ssh, packages, settings);
                    installation = await manager.DetectAsync();
                    if (installation is not null)
                        status = await manager.GetStatusAsync(installation);
                }
            }
        }
        catch (KeeneticException ex)
        {
            sshError = ex.Message;
        }

        if (options.Json)
        {
            var payload = new
            {
                rci = new
                {
                    configured = !string.IsNullOrWhiteSpace(settings.BaseUrl),
                    authenticated = hasRci,
                    hostname = snapshot?.Hostname,
                    domainname = snapshot?.DomainName,
                    cpuload = snapshot?.CpuLoad,
                    memory = snapshot?.Memory,
                    uptimeSeconds = snapshot?.UptimeSeconds,
                    connections = snapshot?.Connections,
                },
                ssh = new
                {
                    host = settings.EffectiveSshHost,
                    port = settings.SshPort,
                    user = settings.EffectiveSshUser,
                    error = sshError,
                },
                packageManager = packages?.Command,
                nfqws = installation is null ? null : new
                {
                    name = installation.DisplayName,
                    package = installation.Package,
                    initScript = installation.InitScript,
                    state = status?.StateText,
                    version = status?.Version,
                },
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, JsonOutput));
            return ExitOk;
        }

        WriteRow("RCI", string.IsNullOrWhiteSpace(settings.BaseUrl) ? "не настроен" : (hasRci ? "ok" : "не авторизован"));
        WriteRow("Роутер", snapshot?.DisplayName ?? settings.BaseUrl);
        if (snapshot is not null)
        {
            if (snapshot.CpuLoad is { } cpu) WriteRow("CPU", cpu + "%");
            if (snapshot.Memory is { Length: > 0 } mem) WriteRow("RAM", mem);
            if (snapshot.UptimeSeconds is { } seconds)
            {
                var ts = TimeSpan.FromSeconds(seconds);
                WriteRow("Uptime", $"{ts.Days} д. {ts.Hours} ч. {ts.Minutes} мин.");
            }
            if (snapshot.Connections is { } connections) WriteRow("Соединений", connections.ToString());
        }

        WriteRow("SSH", sshError ?? $"{settings.EffectiveSshUser}@{settings.EffectiveSshHost}:{settings.SshPort}");
        WriteRow("Менеджер пакетов", packages?.Command ?? "не найден");

        if (installation is null)
        {
            WriteRow("NFQWS", "не установлен");
        }
        else
        {
            WriteRow(installation.DisplayName, $"{status?.StateText ?? "?"}, версия {status?.Version ?? "?"}");
            WriteRow("Пакет", installation.Package);
            WriteRow("init-скрипт", installation.InitScript);
        }

        return ExitOk;
    }

    private static async Task<int> CheckAsync(Options options)
    {
        var ssh = BuildSsh(options);
        var packages = await RequirePackageManagerAsync(options, ssh);

        var manager = new NfqwsManager(ssh, packages, options.Settings);
        var installation = await manager.DetectAsync();
        var report = installation is null ? null : await manager.CheckUpdatesAsync(installation);

        Progress(options, "Чтение полного списка обновлений…");
        var all = await packages.ListUpgradableAsync();

        if (options.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                packageManager = packages.Command,
                nfqws = report?.Updates,
                updates = all,
            }, JsonOutput));
        }
        else
        {
            if (report is null)
            {
                Console.WriteLine("NFQWS не установлен.");
            }
            else if (!report.HasUpdates)
            {
                Console.WriteLine($"NFQWS ({installation!.DisplayName}): обновлений нет.");
            }
            else
            {
                Console.WriteLine($"NFQWS ({installation!.DisplayName}): доступны обновления");
                foreach (var update in report.Updates) Console.WriteLine("  " + update);
            }

            Console.WriteLine(all.Count == 0
                ? "Всего пакетов: обновлений нет."
                : $"Всего пакетов: доступно обновлений {all.Count}.");
        }

        var hasUpdates = all.Count > 0 || report is { HasUpdates: true };
        return hasUpdates ? ExitUpdatesAvailable : ExitOk;
    }

    private static async Task<int> UpdateAsync(Options options)
    {
        using var checker = new AppUpdateChecker();
        var info = await checker.CheckAsync();

        if (options.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                current = info.CurrentVersion,
                latest = info.LatestVersion,
                hasUpdate = info.HasUpdate,
                releaseUrl = info.ReleaseUrl,
                publishedAt = info.PublishedAt,
                assets = info.Assets,
            }, JsonOutput));
        }
        else
        {
            WriteRow("Установлено", info.CurrentVersion);
            WriteRow("Последний релиз", info.LatestVersion);

            if (info.HasUpdate)
            {
                Console.WriteLine($"Доступно обновление приложения {info.LatestVersion}.");
                Console.WriteLine("Страница релиза: " + info.ReleaseUrl);
                if (info.Assets.Count > 0)
                    Console.WriteLine("Файлы: " + string.Join(", ", info.Assets));
            }
            else
            {
                Console.WriteLine("Установлена последняя версия приложения.");
            }
        }

        if (options.Open && info.HasUpdate)
            AppUpdateChecker.OpenReleasePage(info.ReleaseUrl);

        return info.HasUpdate ? ExitUpdatesAvailable : ExitOk;
    }

    private static async Task<int> NfqwsAsync(Options options, List<string> rest)
    {
        var action = rest.Count > 0 ? rest[0].ToLowerInvariant() : "status";
        var ssh = BuildSsh(options);
        var packages = await RequirePackageManagerAsync(options, ssh);
        var manager = new NfqwsManager(ssh, packages, options.Settings);
        var installation = await manager.DetectAsync();

        if (installation is null)
        {
            Console.Error.WriteLine("NFQWS не найден на роутере (нет init-скрипта S51nfqws2/S51nfqws).");
            return ExitError;
        }

        switch (action)
        {
            case "status":
            {
                var status = await manager.GetStatusAsync(installation);
                if (options.Json)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        name = installation.DisplayName,
                        package = installation.Package,
                        initScript = installation.InitScript,
                        state = status.StateText,
                        running = status.State == NfqwsServiceState.Running,
                        version = status.Version,
                    }, JsonOutput));
                }
                else
                {
                    WriteRow(installation.DisplayName, status.StateText);
                    WriteRow("Версия", status.Version ?? "?");
                    WriteRow("Пакет", installation.Package);
                }
                return ExitOk;
            }

            case "start":
            case "stop":
            case "restart":
            {
                var result = action switch
                {
                    "start" => await manager.StartAsync(installation),
                    "stop" => await manager.StopAsync(installation),
                    _ => await manager.RestartAsync(installation),
                };
                WriteResult(options, result);
                var status = await manager.GetStatusAsync(installation);
                Progress(options, $"{installation.DisplayName}: {status.StateText}");
                return result.Ok ? ExitOk : ExitError;
            }

            case "check":
            case "update":
            {
                var report = await manager.CheckUpdatesAsync(installation);
                if (!report.HasUpdates)
                {
                    if (options.Json)
                        Console.WriteLine(JsonSerializer.Serialize(new { nfqws = Array.Empty<PackageUpdate>() }, JsonOutput));
                    else
                        Console.WriteLine($"NFQWS ({installation.DisplayName}): обновлений нет.");
                    return ExitOk;
                }

                if (options.Json && action == "check")
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { nfqws = report.Updates }, JsonOutput));
                    return ExitUpdatesAvailable;
                }

                if (action == "check")
                {
                    Console.WriteLine($"NFQWS ({installation.DisplayName}): доступны обновления");
                    foreach (var update in report.Updates) Console.WriteLine("  " + update);
                    return ExitUpdatesAvailable;
                }

                Console.WriteLine("Будут установлены:");
                foreach (var update in report.Updates) Console.WriteLine("  " + update);

                if (!Confirm(options, "Установить обновления?"))
                    return ExitError;

                var install = await manager.InstallUpdatesAsync(installation, report.Updates);
                WriteResult(options, install);
                return install.Ok ? ExitOk : ExitError;
            }

            default:
                throw new CliUsageException($"неизвестное действие «{action}» (status|start|stop|restart|check|update)");
        }
    }

    private static async Task<int> PackagesAsync(Options options, List<string> rest)
    {
        var action = rest.Count > 0 ? rest[0].ToLowerInvariant() : "list";
        var ssh = BuildSsh(options);
        var packages = await RequirePackageManagerAsync(options, ssh);

        switch (action)
        {
            case "list":
            {
                var updates = await packages.ListUpgradableAsync();
                PrintUpdates(options, updates);
                return updates.Count > 0 ? ExitUpdatesAvailable : ExitOk;
            }

            case "check":
            {
                Progress(options, "opkg update…");
                var index = await packages.UpdateIndexAsync();
                if (!index.Ok && index.Combined.Length > 0)
                    Console.Error.WriteLine(index.Combined);

                var updates = await packages.ListUpgradableAsync();
                PrintUpdates(options, updates);
                return updates.Count > 0 ? ExitUpdatesAvailable : ExitOk;
            }

            case "upgrade":
            {
                var all = rest.Contains("--all") || rest.Contains("-a");
                var explicitPackages = rest.Skip(1).Where(x => !x.StartsWith('-')).ToList();

                IReadOnlyList<PackageUpdate> updates;
                if (all)
                {
                    Progress(options, "opkg update…");
                    await packages.UpdateIndexAsync();
                    updates = await packages.ListUpgradableAsync();
                }
                else if (explicitPackages.Count > 0)
                {
                    updates = explicitPackages.Select(p => new PackageUpdate(p, "?", "?")).ToList();
                }
                else
                {
                    updates = await packages.ListUpgradableAsync();
                }

                if (updates.Count == 0)
                {
                    Console.WriteLine("Обновлять нечего.");
                    return ExitOk;
                }

                if (explicitPackages.Count == 0)
                {
                    Console.WriteLine("Будут обновлены:");
                    foreach (var update in updates) Console.WriteLine("  " + update);
                }

                if (!Confirm(options, "Обновить пакеты?"))
                    return ExitError;

                var result = await packages.UpgradeAsync(updates.Select(u => u.Package).ToList());
                WriteResult(options, result);
                return result.Ok ? ExitOk : ExitError;
            }

            default:
                throw new CliUsageException($"неизвестное действие «{action}» (list|check|upgrade)");
        }
    }

    private static int ConfigAsync(Options options, List<string> rest)
    {
        var action = rest.Count > 0 ? rest[0].ToLowerInvariant() : "path";
        switch (action)
        {
            case "path":
                Console.WriteLine(SettingsStore.DefaultPath);
                return ExitOk;

            case "show":
            {
                var displayed = options.Settings.Clone();
                displayed.Password = Mask(displayed.Password);
                displayed.SshPass = Mask(displayed.SshPass);
                displayed.NfqwsWebPass = Mask(displayed.NfqwsWebPass);
                Console.WriteLine(JsonSerializer.Serialize(displayed, JsonOutput));
                return ExitOk;
            }

            case "init":
            {
                var force = rest.Contains("--force");
                if (SettingsStore.Exists(options.ConfigPath) && !force)
                {
                    Console.Error.WriteLine($"Файл уже существует: {SettingsStore.DefaultPath} (используйте --force)");
                    return ExitError;
                }

                SettingsStore.Save(options.Settings, options.ConfigPath);
                Console.WriteLine("Сохранено: " + (options.ConfigPath ?? SettingsStore.DefaultPath));
                return ExitOk;
            }

            default:
                throw new CliUsageException($"неизвестное действие «{action}» (path|show|init)");
        }
    }

    // ================= HELPERS =================

    private static SshOptions BuildSsh(Options options)
    {
        var settings = options.Settings;
        var host = settings.EffectiveSshHost;
        if (string.IsNullOrWhiteSpace(host))
            throw new KeeneticException("не задан SSH-хост (--ssh-host, SshHost или BaseUrl в settings.json)");
        if (string.IsNullOrEmpty(settings.SshPass))
            throw new KeeneticException("не задан SSH-пароль (--ssh-password, KEENETIC_SSH_PASSWORD или settings.json)");

        return new SshOptions
        {
            Host = host,
            Port = settings.SshPort,
            User = settings.EffectiveSshUser,
            Password = settings.SshPass,
            CommandTimeout = settings.CommandTimeout,
        };
    }

    private static async Task<IPackageManager> RequirePackageManagerAsync(Options options, SshOptions ssh)
    {
        var probe = await SshShell.RunAsync(ssh, "echo ok", TimeSpan.FromSeconds(20));
        if (!probe.Ok)
            throw new KeeneticException($"SSH {ssh.Describe()} недоступен: {probe.Error.Trim()}");

        return await PackageManagers.DetectAsync(ssh, options.PackageManager)
               ?? throw new KeeneticException("на роутере не найден opkg/apk");
    }

    private static void PrintUpdates(Options options, IReadOnlyList<PackageUpdate> updates)
    {
        if (options.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { updates }, JsonOutput));
            return;
        }

        if (updates.Count == 0)
        {
            Console.WriteLine("Обновлений нет.");
            return;
        }

        Console.WriteLine($"Доступно обновлений: {updates.Count}");
        foreach (var update in updates) Console.WriteLine("  " + update);
    }

    private static void WriteResult(Options options, SshResult result)
    {
        if (result.Combined.Length > 0)
            Console.WriteLine(result.Combined);
        if (!result.Ok && result.Combined.Length == 0)
            Console.Error.WriteLine($"Команда завершилась с кодом {result.ExitCode}.");
        if (result.Ok) Console.WriteLine("Готово.");
    }

    private static bool Confirm(Options options, string question)
    {
        if (options.Yes) return true;

        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Нужен флаг --yes: нет интерактивного ввода.");
            return false;
        }

        Console.Error.Write(question + " [y/N] ");
        var answer = Console.ReadLine();
        return answer is not null && answer.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteRow(string name, string value) =>
        Console.WriteLine($"{name + ":",-22}{value}");

    private static void Progress(Options options, string message) =>
        Console.Error.WriteLine(message);

    private static string Mask(string value) => value.Length == 0 ? "" : "***";

    // ================= ARGUMENTS =================

    private sealed class Options
    {
        public string? ConfigPath;
        public AppSettings Settings = new();
        public bool Json;
        public bool Yes;
        public bool Quiet;
        public bool Open;
        public bool Help;
        public bool Version;
        public PackageManagerKind? PackageManager;
        public readonly List<string> Args = new();
    }

    private sealed class CliUsageException(string message) : Exception(message);

    private static Options Parse(string[] options1)
    {
        var options = new Options();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var knownValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--config", "--base-url", "--login", "--password",
            "--ssh-host", "--ssh-port", "--ssh-user", "--ssh-password",
            "--web-url", "--web-login", "--web-password",
            "--timeout", "--package-manager",
        };

        var knownFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--help", "-h", "--version", "--json", "--yes", "-y", "--quiet", "-q", "--insecure", "--open",
        };

        for (var i = 0; i < options1.Length; i++)
        {
            var arg = options1[i];

            if (arg.Length == 0 || arg[0] != '-' || arg == "-")
            {
                options.Args.Add(arg);
                continue;
            }

            var name = arg;
            string? inline = null;
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var equals = arg.IndexOf('=');
                if (equals > 2)
                {
                    name = arg[..equals];
                    inline = arg[(equals + 1)..];
                }
            }

            if (knownFlags.Contains(name))
            {
                flags.Add(name);
                continue;
            }

            if (!knownValues.Contains(name))
                throw new CliUsageException($"неизвестный параметр «{name}»");

            var value = inline;
            if (value is null)
            {
                if (i + 1 >= options1.Length)
                    throw new CliUsageException($"для {name} нужно значение");
                value = options1[++i];
            }

            values[name] = value;
        }

        options.Help = flags.Contains("--help") || flags.Contains("-h");
        options.Version = flags.Contains("--version");
        options.Json = flags.Contains("--json");
        options.Yes = flags.Contains("--yes") || flags.Contains("-y");
        options.Quiet = flags.Contains("--quiet") || flags.Contains("-q");
        options.Open = flags.Contains("--open");

        options.ConfigPath = values.GetValueOrDefault("--config");
        options.Settings = SettingsStore.Load(options.ConfigPath);

        if (values.TryGetValue("--base-url", out var baseUrl)) options.Settings.BaseUrl = baseUrl;
        if (values.TryGetValue("--login", out var login)) options.Settings.Login = login;
        if (values.TryGetValue("--password", out var password)) options.Settings.Password = password;
        if (values.TryGetValue("--ssh-host", out var sshHost)) options.Settings.SshHost = sshHost;
        if (values.TryGetValue("--ssh-user", out var sshUser)) options.Settings.SshUser = sshUser;
        if (values.TryGetValue("--ssh-password", out var sshPassword)) options.Settings.SshPass = sshPassword;
        if (values.TryGetValue("--web-url", out var webUrl)) options.Settings.NfqwsWebUrl = webUrl;
        if (values.TryGetValue("--web-login", out var webLogin)) options.Settings.NfqwsWebLogin = webLogin;
        if (values.TryGetValue("--web-password", out var webPassword)) options.Settings.NfqwsWebPass = webPassword;

        if (values.TryGetValue("--ssh-port", out var portText))
        {
            if (!int.TryParse(portText, out var port) || port is <= 0 or > 65535)
                throw new CliUsageException($"некорректный --ssh-port: {portText}");
            options.Settings.SshPort = port;
        }

        if (values.TryGetValue("--timeout", out var timeoutText))
        {
            if (!int.TryParse(timeoutText, out var timeout) || timeout <= 0)
                throw new CliUsageException($"некорректный --timeout: {timeoutText}");
            options.Settings.CommandTimeoutSeconds = timeout;
        }

        if (values.TryGetValue("--package-manager", out var pm))
        {
            options.PackageManager = pm.ToLowerInvariant() switch
            {
                "opkg" => PackageManagerKind.Opkg,
                "apk" => PackageManagerKind.Apk,
                "auto" => (PackageManagerKind?)null,
                _ => throw new CliUsageException("--package-manager: ожидается opkg, apk или auto"),
            };
        }

        if (flags.Contains("--insecure")) options.Settings.AllowUntrustedTls = true;

        // переменные окружения — только если явно не задано в командной строке
        if (!values.ContainsKey("--password") && Environment.GetEnvironmentVariable("KEENETIC_PASSWORD") is { Length: > 0 } envPassword)
            options.Settings.Password = envPassword;
        if (!values.ContainsKey("--ssh-password") && Environment.GetEnvironmentVariable("KEENETIC_SSH_PASSWORD") is { Length: > 0 } envSshPassword)
            options.Settings.SshPass = envSshPassword;
        if (!values.ContainsKey("--base-url") && Environment.GetEnvironmentVariable("KEENETIC_BASE_URL") is { Length: > 0 } envBaseUrl)
            options.Settings.BaseUrl = envBaseUrl;
        if (!values.ContainsKey("--ssh-host") && Environment.GetEnvironmentVariable("KEENETIC_SSH_HOST") is { Length: > 0 } envSshHost)
            options.Settings.SshHost = envSshHost;

        return options;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            keenetic-cli — управление роутером Keenetic/Netcraze (RCI + Entware SSH).

            Использование:
              keenetic-cli [параметры] <команда> [аргументы]

            Команды:
              info                        состояние роутера, менеджер пакетов, nfqws
              check                       проверить обновления NFQWS и всех пакетов
              update                      проверить обновление самого приложения
              nfqws status|start|stop|restart
              nfqws check                 только проверить обновления nfqws2-keenetic
              nfqws update [--yes]        установить обновления и перезапустить службу
              packages list|check
              packages upgrade [--all] [--yes]
              config path|show|init [--force]

            Параметры:
              --config <путь>             settings.json (по умолчанию см. config path)
              --base-url <url>            RCI, например https://192.168.1.1
              --login/--password          учётные данные RCI
              --ssh-host/--ssh-port/--ssh-user/--ssh-password
              --web-url/--web-login/--web-password
              --package-manager opkg|apk|auto
              --insecure                  принимать самоподписанный TLS-сертификат
              --timeout <сек>             таймаут SSH-команды (по умолчанию 300)
              --json                      машиночитаемый вывод
              --yes, -y                   не спрашивать подтверждение
              --quiet, -q                 без лишних сообщений
              --open                      открыть страницу релиза (для update)
              --version, --help

            Переменные окружения:
              KEENETIC_CONFIG_DIR, KEENETIC_BASE_URL, KEENETIC_PASSWORD,
              KEENETIC_SSH_HOST, KEENETIC_SSH_PASSWORD, KEENETIC_UPDATE_REPO

            Коды возврата: 0 — успех, 1 — ошибка, 2 — неверные аргументы,
                           3 — доступны обновления (для check/update/list).

            Примеры:
              keenetic-cli info
              keenetic-cli update
              keenetic-cli update --open
              keenetic-cli --ssh-host 192.168.1.1 --json nfqws check
              keenetic-cli nfqws update --yes
              keenetic-cli packages upgrade --all --yes
            """);
    }
}
