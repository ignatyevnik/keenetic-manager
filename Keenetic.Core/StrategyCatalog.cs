using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Keenetic.Core;

/// <summary>Пресет стратегии nfqws2 (из каталога nfqws-keenetic-web).</summary>
public sealed class StrategyPreset
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string BaseArgs { get; init; } = "";
    public IReadOnlyDictionary<string, string> Args { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public override string ToString() => Name;
}

/// <summary>
/// Каталог пресетов стратегий и применение пресета к конфигу.
/// Порт strategyPresets.ts из nfqws-keenetic-web (MIT); каталог — strategies/catalog.json оттуда же.
/// </summary>
public sealed class StrategyCatalog
{
    private static readonly Regex BlobAliasRegex = new(@"^--blob=(\w+):", RegexOptions.Compiled);
    private static readonly Regex FilterPortsRegex = new(@"--filter-(?:tcp|udp)=([0-9,:-]+)", RegexOptions.Compiled);
    private static readonly Regex PortRegex = new(@"^(\d+)(?:[:-](\d+))?$", RegexOptions.Compiled);

    public string? Source { get; init; }
    public string? Revision { get; init; }
    public StrategyPreset? DefaultPreset { get; init; }
    public IReadOnlyList<StrategyPreset> Presets { get; init; } = Array.Empty<StrategyPreset>();

    public static StrategyCatalog Load()
    {
        var json = StrategyResources.ReadResource("catalog.json");
        if (json is null)
            return new StrategyCatalog();

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var defaultPreset = root.TryGetProperty("defaultPreset", out var defaultElement)
            ? ParsePreset(defaultElement)
            : null;

        var presets = new List<StrategyPreset>();
        if (root.TryGetProperty("presets", out var presetsElement) && presetsElement.ValueKind == JsonValueKind.Array)
            presets.AddRange(presetsElement.EnumerateArray().Select(ParsePreset));

        return new StrategyCatalog
        {
            Source = ReadString(root, "source"),
            Revision = ReadString(root, "revision"),
            DefaultPreset = defaultPreset,
            Presets = presets,
        };
    }

    private static StrategyPreset ParsePreset(JsonElement element)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.TryGetProperty("args", out var argsElement) && argsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in argsElement.EnumerateObject())
                args[property.Name] = property.Value.GetString() ?? "";
        }

        return new StrategyPreset
        {
            Id = ReadString(element, "id") ?? "",
            Name = ReadString(element, "name") ?? "",
            BaseArgs = ReadString(element, "base") ?? "",
            Args = args,
        };
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Применяет пресет к одному разделу, добавляя базовые аргументы и порты.</summary>
    public static NfqwsConfigValues ApplyPreset(NfqwsConfigValues config, string presetKey, StrategyPreset preset)
    {
        var next = config.Clone();
        var strategy = preset.Args.TryGetValue(presetKey, out var value) ? value : "";
        next.SetStrategy(presetKey, strategy);

        var activeArgs = ActiveText(string.Join("\n", NfqwsConfigSchema.StrategyKeys.Select(next.GetStrategy)));

        bool UsesBlob(string alias) =>
            Regex.IsMatch(activeArgs, $@"(?:[=,#]){Regex.Escape(alias)}(?=[: ,\s]|$)");

        var baseLines = config.BaseArgs.Split('\n').ToList();
        var baseActive = ActiveText(string.Join("\n", baseLines));

        foreach (var option in ActiveText(preset.BaseArgs).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (option.StartsWith("--fastpath-workaround=", StringComparison.Ordinal) &&
                Regex.IsMatch(baseActive, @"(?:^|\s)--fastpath-workaround="))
            {
                continue;
            }

            var aliasMatch = BlobAliasRegex.Match(option);
            if (aliasMatch.Success)
            {
                var alias = aliasMatch.Groups[1].Value;
                var baseHasAlias = baseLines.Any(line =>
                    line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .Any(token => token.StartsWith($"--blob={alias}:", StringComparison.Ordinal)));

                if (!UsesBlob(alias) || baseHasAlias) continue;
            }

            var exists = baseLines.Any(line =>
                line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(option, StringComparer.Ordinal));
            if (!exists) baseLines.Add(option);
        }

        next.BaseArgs = string.Join("\n", baseLines);

        foreach (var protocol in new[] { "tcp", "udp" })
        {
            var ports = new List<string>();
            var pattern = new Regex($@"--filter-{protocol}=([0-9,:-]+)");
            var matchesText = ActiveText(strategy);
            foreach (Match match in pattern.Matches(matchesText))
                ports.AddRange(match.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries));

            if (ports.Count == 0) continue;

            if (protocol == "tcp") next.TcpPorts = MergePorts(config.TcpPorts, ports);
            else next.UdpPorts = MergePorts(config.UdpPorts, ports);
        }

        return next;
    }

    public static bool ExceedsPortLimit(string ports) => NfqwsConfigDocument.PortLimitExceeded(ports);

    public static string MergePorts(string existing, IEnumerable<string> required)
    {
        var ranges = new List<(int Low, int High)>();
        var others = new List<string>();

        foreach (var port in existing.Split(',', StringSplitOptions.RemoveEmptyEntries).Concat(required))
        {
            if (port.Length == 0) continue;
            var match = PortRegex.Match(port);
            if (!match.Success)
            {
                if (!others.Contains(port, StringComparer.Ordinal)) others.Add(port);
                continue;
            }

            var low = int.Parse(match.Groups[1].Value);
            var high = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : low;
            ranges.Add((low, high));
        }

        ranges.Sort((a, b) => a.Low.CompareTo(b.Low));
        var merged = new List<(int Low, int High)>();
        foreach (var range in ranges)
        {
            if (merged.Count > 0 && range.Low <= merged[^1].High + 1)
                merged[^1] = (merged[^1].Low, Math.Max(merged[^1].High, range.High));
            else
                merged.Add(range);
        }

        return string.Join(",", merged.Select(r => r.Low == r.High ? r.Low.ToString() : $"{r.Low}:{r.High}").Concat(others));
    }

    /// <summary>Строки без комментариев (как activeText в веб-панели).</summary>
    public static string ActiveText(string text) =>
        string.Join("\n", text.Split('\n').Where(line => !line.TrimStart().StartsWith('#')));
}

/// <summary>Списки ipset из каталога стратегий: нужны, если пресет ссылается на /etc/nfqws2/lists/…</summary>
public static class StrategyResources
{
    private static readonly Regex ListReferenceRegex = new(
        @"(?:/opt)?/etc/nfqws2/lists/([a-zA-Z0-9_.-]+\.list)(?=[\s""']|$)",
        RegexOptions.Compiled);

    public static IReadOnlyList<string> ListNames { get; } =
    [
        "ipset_amazon.list",
        "ipset_cf_full.list",
        "ipset_do.list",
        "ipset_ovh.list",
    ];

    public static string? ReadList(string name) => ReadResource(name);

    public static IReadOnlyList<string> ReferencedLists(string configText) =>
        ListReferenceRegex.Matches(configText)
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    internal static string? ReadResource(string suffix)
    {
        var assembly = typeof(StrategyResources).Assembly;
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(candidate => candidate.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (name is null) return null;

        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null) return null;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
