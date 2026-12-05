using System.Text;
using System.Text.RegularExpressions;

namespace Keenetic.Core;

public enum NfqwsExtraArgsMode
{
    Auto,
    List,
    All,
}

public enum NfqwsFieldKind
{
    Text,
    Multiline,
    Boolean,
    ExtraArgsMode,
}

public sealed record NfqwsConfigField(string Key, string Label, NfqwsFieldKind Kind, string? PresetKey = null);

/// <summary>
/// Значения nfqws2.conf, с которыми работают форма и пресеты стратегий.
/// Порт структуры NfqwsConfig из nfqws-keenetic-web (MIT).
/// </summary>
public sealed class NfqwsConfigValues
{
    public string IspInterface { get; set; } = "";
    public string BaseArgs { get; set; } = "";
    public string Args { get; set; } = "";
    public string ArgsQuic { get; set; } = "";
    public string ArgsUdp { get; set; } = "";
    public string ArgsIpset { get; set; } = "";
    public string ArgsCustom { get; set; } = "";
    public NfqwsExtraArgsMode ExtraArgs { get; set; } = NfqwsExtraArgsMode.Auto;
    public string TcpPorts { get; set; } = "";
    public string UdpPorts { get; set; } = "";
    public string PolicyName { get; set; } = "";
    public bool PolicyExclude { get; set; }
    public bool Ipv6Enabled { get; set; }
    public bool LogLevel { get; set; }

    public NfqwsConfigValues Clone() => (NfqwsConfigValues)MemberwiseClone();

    public string Get(string key) => key switch
    {
        "ISP_INTERFACE" => IspInterface,
        "NFQWS_BASE_ARGS" => BaseArgs,
        "NFQWS_ARGS" => Args,
        "NFQWS_ARGS_QUIC" => ArgsQuic,
        "NFQWS_ARGS_UDP" => ArgsUdp,
        "NFQWS_ARGS_IPSET" => ArgsIpset,
        "NFQWS_ARGS_CUSTOM" => ArgsCustom,
        "NFQWS_EXTRA_ARGS" => ExtraArgsText,
        "TCP_PORTS" => TcpPorts,
        "UDP_PORTS" => UdpPorts,
        "POLICY_NAME" => PolicyName,
        "POLICY_EXCLUDE" => PolicyExclude ? "1" : "0",
        "IPV6_ENABLED" => Ipv6Enabled ? "1" : "0",
        "LOG_LEVEL" => LogLevel ? "1" : "0",
        _ => "",
    };

    public void Set(string key, string value)
    {
        switch (key)
        {
            case "ISP_INTERFACE": IspInterface = value; break;
            case "NFQWS_BASE_ARGS": BaseArgs = value; break;
            case "NFQWS_ARGS": Args = value; break;
            case "NFQWS_ARGS_QUIC": ArgsQuic = value; break;
            case "NFQWS_ARGS_UDP": ArgsUdp = value; break;
            case "NFQWS_ARGS_IPSET": ArgsIpset = value; break;
            case "NFQWS_ARGS_CUSTOM": ArgsCustom = value; break;
            case "NFQWS_EXTRA_ARGS": ExtraArgs = ParseMode(value); break;
            case "TCP_PORTS": TcpPorts = value; break;
            case "UDP_PORTS": UdpPorts = value; break;
            case "POLICY_NAME": PolicyName = value; break;
            case "POLICY_EXCLUDE": PolicyExclude = IsTrue(value); break;
            case "IPV6_ENABLED": Ipv6Enabled = IsTrue(value); break;
            case "LOG_LEVEL": LogLevel = IsTrue(value); break;
        }
    }

    public string GetStrategy(string key) => Get(key);

    public void SetStrategy(string key, string value) => Set(key, value);

    public bool IsDefault(string key) => Get(key) == DefaultText(key);

    public static string DefaultText(string key) => key switch
    {
        "NFQWS_EXTRA_ARGS" => "MODE_AUTO",
        "POLICY_EXCLUDE" or "IPV6_ENABLED" or "LOG_LEVEL" => "0",
        _ => "",
    };

    public string ExtraArgsText => ExtraArgs switch
    {
        NfqwsExtraArgsMode.List => "MODE_LIST",
        NfqwsExtraArgsMode.All => "MODE_ALL",
        _ => "MODE_AUTO",
    };

    public static NfqwsExtraArgsMode ParseMode(string value)
    {
        var text = value.Trim().TrimStart('$');
        if (text.StartsWith("MODE_", StringComparison.OrdinalIgnoreCase)) text = text[5..];
        return text.ToUpperInvariant() switch
        {
            "LIST" => NfqwsExtraArgsMode.List,
            "ALL" => NfqwsExtraArgsMode.All,
            _ => NfqwsExtraArgsMode.Auto,
        };
    }

    public static bool IsTrue(string value)
    {
        var text = value.Trim().ToLowerInvariant();
        return text is "1" or "true" or "yes" or "on";
    }
}

/// <summary>Схема полей формы nfqws2.conf (порядок и подписи для UI).</summary>
public static class NfqwsConfigSchema
{
    public static IReadOnlyList<NfqwsConfigField> Fields { get; } =
    [
        new("ISP_INTERFACE", "Интерфейс провайдера", NfqwsFieldKind.Text),
        new("NFQWS_BASE_ARGS", "Базовые аргументы", NfqwsFieldKind.Multiline),
        new("NFQWS_ARGS", "HTTP/HTTPS-стратегия", NfqwsFieldKind.Multiline, "NFQWS_ARGS"),
        new("NFQWS_ARGS_QUIC", "QUIC-стратегия", NfqwsFieldKind.Multiline, "NFQWS_ARGS_QUIC"),
        new("NFQWS_ARGS_UDP", "UDP-стратегия", NfqwsFieldKind.Multiline, "NFQWS_ARGS_UDP"),
        new("NFQWS_ARGS_IPSET", "IPSet-аргументы", NfqwsFieldKind.Multiline),
        new("NFQWS_ARGS_CUSTOM", "Дополнительная стратегия", NfqwsFieldKind.Multiline, "NFQWS_ARGS_CUSTOM"),
        new("NFQWS_EXTRA_ARGS", "Режим  NFQWS_EXTRA_ARGS", NfqwsFieldKind.ExtraArgsMode),
        new("TCP_PORTS", "TCP-порты", NfqwsFieldKind.Text),
        new("UDP_PORTS", "UDP-порты", NfqwsFieldKind.Text),
        new("POLICY_NAME", "Имя политики", NfqwsFieldKind.Text),
        new("POLICY_EXCLUDE", "Исключить политику", NfqwsFieldKind.Boolean),
        new("IPV6_ENABLED", "IPv6", NfqwsFieldKind.Boolean),
        new("LOG_LEVEL", "Подробный лог", NfqwsFieldKind.Boolean),
    ];

    public static IReadOnlyList<string> StrategyKeys { get; } = ["NFQWS_ARGS", "NFQWS_ARGS_QUIC", "NFQWS_ARGS_UDP", "NFQWS_ARGS_CUSTOM"];
}

/// <summary>
/// Разбор и форматирование nfqws2.conf с сохранением комментариев, кавычек и многострочных значений.
/// Порт configParser.ts из nfqws-keenetic-web (MIT).
/// </summary>
public sealed class NfqwsConfigDocument
{
    private static readonly string[] KnownKeys =
    [
        "ISP_INTERFACE", "NFQWS_BASE_ARGS", "NFQWS_ARGS", "NFQWS_ARGS_QUIC", "NFQWS_ARGS_UDP",
        "NFQWS_ARGS_IPSET", "NFQWS_ARGS_CUSTOM", "NFQWS_EXTRA_ARGS", "IPV6_ENABLED", "TCP_PORTS",
        "UDP_PORTS", "POLICY_NAME", "POLICY_EXCLUDE", "LOG_LEVEL",
    ];

    private static readonly Regex VariableRegex = new(@"\$(\w+)|\$\{(\w+)}", RegexOptions.Compiled);
    private static readonly Regex ModeRegex = new(@"^\$?\{?(MODE_(?:LIST|ALL|AUTO))}?$", RegexOptions.Compiled);

    private NfqwsConfigDocument(string source, NfqwsConfigValues values)
    {
        Source = source;
        Values = values;
    }

    public string Source { get; }

    public NfqwsConfigValues Values { get; }

    public static NfqwsConfigDocument Parse(string source)
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var index = 0;

        while (index < lines.Length)
        {
            var line = lines[index];
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                index++;
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals < 0)
            {
                index++;
                continue;
            }

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();

            if (value.StartsWith('"') || value.StartsWith('\''))
            {
                var quote = value[0];
                value = value[1..];
                var multiline = false;

                while (true)
                {
                    var quoteIndex = value.IndexOf(quote);
                    if (quoteIndex >= 0)
                    {
                        var before = value[..quoteIndex];
                        var after = value[(quoteIndex + 1)..].Trim();
                        value = before;
                        if (after.Length > 0 && !after.StartsWith('#')) value += after;
                        break;
                    }

                    index++;
                    if (index >= lines.Length) break;
                    multiline = true;
                    value += "\n" + lines[index].TrimStart();
                }

                if (multiline)
                    value = Regex.Replace(value, @"\n[ \t]+", "\n");

                value = quote == '"'
                    ? value.Replace("\\\\", "\\").Replace("\\\"", "\"")
                    : value.Replace("\\'", "'");
            }
            else
            {
                var hash = value.IndexOf('#');
                if (hash >= 0) value = value[..hash].Trim();
            }

            raw[key] = value;
            index++;
        }

        var values = new NfqwsConfigValues();
        foreach (var key in KnownKeys)
        {
            if (!raw.TryGetValue(key, out var rawValue)) continue;
            var resolved = Resolve(rawValue, raw);

            switch (key)
            {
                case "IPV6_ENABLED":
                    values.Ipv6Enabled = NfqwsConfigValues.IsTrue(resolved);
                    break;
                case "POLICY_EXCLUDE":
                    values.PolicyExclude = NfqwsConfigValues.IsTrue(resolved);
                    break;
                case "LOG_LEVEL":
                    values.LogLevel = NfqwsConfigValues.IsTrue(resolved);
                    break;
                case "NFQWS_EXTRA_ARGS":
                    values.ExtraArgs = ParseExtraArgs(rawValue, resolved, raw);
                    break;
                default:
                    values.Set(key, resolved);
                    break;
            }
        }

        return new NfqwsConfigDocument(source.Replace("\r\n", "\n"), values);
    }

    private static string Resolve(string value, Dictionary<string, string> raw, int depth = 0)
    {
        if (depth > 5) return value;
        return VariableRegex.Replace(value, match =>
        {
            var name = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            return raw.TryGetValue(name, out var resolved) ? Resolve(resolved, raw, depth + 1) : "";
        });
    }

    private static NfqwsExtraArgsMode ParseExtraArgs(string raw, string resolved, Dictionary<string, string> values)
    {
        var match = ModeRegex.Match(raw.Trim());
        if (match.Success) return NfqwsConfigValues.ParseMode(match.Groups[1].Value);

        foreach (var mode in new[] { "MODE_LIST", "MODE_ALL", "MODE_AUTO" })
        {
            if (values.TryGetValue(mode, out var alias) && alias == resolved)
                return NfqwsConfigValues.ParseMode(mode);
        }

        return NfqwsConfigValues.ParseMode(resolved);
    }

    public string Format(NfqwsConfigValues values)
    {
        var lines = Source.Split('\n').ToList();
        var missing = new HashSet<string>(KnownKeys, StringComparer.Ordinal);
        var index = 0;

        while (index < lines.Count)
        {
            var line = lines[index];
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) { index++; continue; }

            var equals = line.IndexOf('=');
            if (equals < 0) { index++; continue; }

            var key = line[..equals].Trim();
            if (!KnownKeys.Contains(key)) { index++; continue; }

            missing.Remove(key);
            var block = ReadBlock(lines, index);
            var newValue = Stringify(key, values, block);
            var prefix = line[..(equals + 1)];
            lines[index] = prefix + newValue;

            if (block.End > index)
                lines.RemoveRange(index + 1, block.End - index);

            index++;
        }

        foreach (var key in missing)
        {
            if (values.IsDefault(key)) continue;
            var assignment = $"{key}={Stringify(key, values, null)}";
            if (lines.Count > 0 && lines[^1].Length == 0) lines.Insert(lines.Count - 1, assignment);
            else lines.Add(assignment);
        }

        return string.Join("\n", lines);
    }

    private static LineBlock ReadBlock(List<string> lines, int start)
    {
        var line = lines[start];
        var equals = line.IndexOf('=');
        var valuePart = equals < 0 ? "" : line[(equals + 1)..].Trim();
        var quote = valuePart.Length > 0 && (valuePart[0] == '"' || valuePart[0] == '\'') ? valuePart[0] : '\0';
        var end = start;
        var indent = "";
        var hadMultiline = false;

        if (quote != '\0')
        {
            var first = valuePart[1..];
            if (!first.Contains(quote))
            {
                hadMultiline = true;
                var cursor = start + 1;
                while (cursor < lines.Count)
                {
                    var next = lines[cursor];
                    if (indent.Length == 0)
                    {
                        var match = Regex.Match(next, @"^[ \t]*");
                        indent = match.Value;
                    }
                    if (next.Contains(quote)) { end = cursor; break; }
                    cursor++;
                }
            }
        }

        return new LineBlock(start, end, indent, quote, hadMultiline);
    }

    private static string Stringify(string key, NfqwsConfigValues values, LineBlock? block)
    {
        var raw = key switch
        {
            "NFQWS_EXTRA_ARGS" => "$" + values.ExtraArgsText,
            "IPV6_ENABLED" => values.Ipv6Enabled ? "1" : "0",
            "POLICY_EXCLUDE" => values.PolicyExclude ? "1" : "0",
            "LOG_LEVEL" => values.LogLevel ? "1" : "0",
            _ => values.Get(key),
        };

        var quote = block?.Quote ?? '\0';
        var shouldQuote = quote != '\0' || raw.Contains(' ') || raw.Contains('\n') || raw.Length == 0;
        var quoteChar = quote == '\0' ? '"' : quote;

        if (!shouldQuote) return raw;

        if (!raw.Contains('\n')) return $"{quoteChar}{raw}{quoteChar}";

        var indent = string.IsNullOrEmpty(block?.Indent) ? "  " : block.Value.Indent;
        var rendered = string.Join("\n", raw.Split('\n').Select((line, i) => i == 0 ? line : indent + line));
        return $"{quoteChar}{rendered}{quoteChar}";
    }

    /// <summary>xt_multiport: диапазон занимает 2 слота, одиночный порт — 1; лимит 15.</summary>
    public static bool PortLimitExceeded(string ports) =>
        ports.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Sum(port => port.Contains(':') ? 2 : 1) > 15;

    private readonly record struct LineBlock(int Start, int End, string Indent, char Quote, bool HadMultiline);
}
