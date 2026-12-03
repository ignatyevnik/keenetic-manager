using System.Text;
using Renci.SshNet;

namespace Keenetic.Core;

/// <summary>Результат выполнения команды по SSH.</summary>
public sealed record SshResult(string Output, string Error, int ExitCode)
{
    public bool Ok => ExitCode == 0;

    /// <summary>Вывод stdout + stderr + код возврата (если он не нулевой).</summary>
    public string Combined
    {
        get
        {
            var sb = new StringBuilder();
            var stdout = Output.TrimEnd();
            var stderr = Error.TrimEnd();

            if (stdout.Length > 0) sb.Append(stdout);
            if (stderr.Length > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("[stderr] ").Append(stderr);
            }
            if (ExitCode != 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("[exit ").Append(ExitCode).Append(']');
            }
            return sb.ToString();
        }
    }

    public static SshResult Failure(string message, int exitCode = -1) => new("", message, exitCode);
}

/// <summary>Параметры SSH-подключения к Entware.</summary>
public sealed class SshOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = 222;
    public required string User { get; init; }
    public required string Password { get; init; }
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>Entware-пути нужны для opkg/nfqws.</summary>
    public string? PrependPath { get; init; } = "export PATH=/opt/bin:/opt/sbin:$PATH";

    public string Describe() => $"{User}@{Host}:{Port}";
}

/// <summary>Обёртка над SSH.NET: короткое подключение на каждую команду, таймауты, stderr и exit code.</summary>
public static class SshShell
{
    public static SshResult Run(SshOptions options, string command, TimeSpan? timeout = null)
    {
        try
        {
            var authentication = new PasswordAuthenticationMethod(options.User, options.Password);
            var connection = new ConnectionInfo(options.Host, options.Port, options.User, authentication)
            {
                Timeout = options.ConnectTimeout,
            };

            using var client = new SshClient(connection);
            client.Connect();
            try
            {
                var fullCommand = string.IsNullOrWhiteSpace(options.PrependPath)
                    ? command
                    : options.PrependPath + "; " + command;

                using var cmd = client.CreateCommand(fullCommand);
                cmd.CommandTimeout = timeout ?? options.CommandTimeout;

                var stdout = cmd.Execute();
                var stderr = cmd.Error;

                // SSH.NET разных версий отдаёт int или int? — приводим безопасно.
                object? status = cmd.ExitStatus;
                var exitCode = status is null ? -1 : Convert.ToInt32(status);

                return new SshResult(stdout ?? string.Empty, stderr ?? string.Empty, exitCode);
            }
            finally
            {
                if (client.IsConnected) client.Disconnect();
            }
        }
        catch (Exception ex)
        {
            return SshResult.Failure(Describe(ex));
        }
    }

    public static Task<SshResult> RunAsync(
        SshOptions options,
        string command,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Run(options, command, timeout), cancellationToken);

    /// <summary>Экранирование аргумента для sh.</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string Describe(Exception ex)
    {
        var root = ex.GetBaseException();
        var message = root.Message;
        return string.IsNullOrWhiteSpace(message) ? ex.GetType().Name : $"{ex.GetType().Name}: {message}";
    }
}
