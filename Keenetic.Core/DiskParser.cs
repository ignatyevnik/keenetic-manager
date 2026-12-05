using System.Globalization;
using System.Text.Json;

namespace Keenetic.Core;

/// <summary>
/// Разбор ответа RCI про медиа-устройства (USB-диски и внутреннюю память).
/// rci/show/media отдаёт объект устройств в корне, CLI-парсер — под ключом media.
/// </summary>
public static class DiskParser
{
    public static IReadOnlyList<DiskRow> ParseMedia(string? json)
    {
        var rows = new List<DiskRow>();
        if (string.IsNullOrWhiteSpace(json)) return rows;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("parse", out var parse)) root = parse;

            JsonElement media;
            if (root.TryGetProperty("media", out var wrapped))
                media = wrapped;
            else if (root.ValueKind == JsonValueKind.Object && LooksLikeMediaMap(root))
                media = root;
            else
                return rows;

            if (media.ValueKind == JsonValueKind.Object)
            {
                foreach (var device in media.EnumerateObject())
                    AddDevice(rows, device.Name, device.Value);
            }
            else if (media.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var item in media.EnumerateArray())
                {
                    var id = ReadString(item, "name");
                    if (string.IsNullOrWhiteSpace(id)) id = $"media{index}";
                    AddDevice(rows, id, item);
                    index++;
                }
            }
        }
        catch (JsonException)
        {
            // некорректный ответ — пустой список
        }

        return rows;
    }

    private static bool LooksLikeMediaMap(JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object) continue;
            if (property.Value.TryGetProperty("bus", out _) ||
                property.Value.TryGetProperty("partition", out _) ||
                property.Value.TryGetProperty("size", out _))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddDevice(List<DiskRow> rows, string id, JsonElement item)
    {
        var sizeBytes = ParseBytes(ReadString(item, "size"));

        var product = ReadString(item, "product");
        var manufacturer = ReadString(item, "manufacturer");
        var name = string.IsNullOrWhiteSpace(product) ? id : product;
        if (!string.IsNullOrWhiteSpace(manufacturer) &&
            !name.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase))
        {
            name = manufacturer + " " + name;
        }

        var bus = ReadString(item, "bus");
        var deviceName = string.IsNullOrWhiteSpace(bus) ? name : $"{name} ({bus.ToUpperInvariant()}, {id})";

        var partitions = new List<DiskRow>();
        if (item.TryGetProperty("partition", out var partitionMap) && partitionMap.ValueKind == JsonValueKind.Object)
        {
            foreach (var partition in partitionMap.EnumerateObject())
            {
                var data = partition.Value;
                if (!string.Equals(ReadString(data, "state"), "MOUNTED", StringComparison.OrdinalIgnoreCase))
                    continue;

                var totalBytes = ParseBytes(ReadString(data, "total"));
                var freeBytes = ParseBytes(ReadString(data, "free"));
                var fileSystem = ReadString(data, "fstype");
                var label = ReadString(data, "label");
                if (string.IsNullOrWhiteSpace(label))
                    label = ReadString(data, "id") ?? partition.Name;

                partitions.Add(new DiskRow(
                    $"{deviceName} — {label}",
                    string.IsNullOrWhiteSpace(fileSystem) ? "—" : fileSystem,
                    ToGb(totalBytes),
                    ToGb(Math.Max(0, totalBytes - freeBytes)),
                    ToGb(freeBytes)));
            }
        }

        if (partitions.Count > 0)
        {
            rows.AddRange(partitions);
            return;
        }

        // Устройство без смонтированных разделов — одна строка с общим размером.
        var totalSize = sizeBytes;
        rows.Add(new DiskRow(
            deviceName,
            "—",
            ToGb(totalSize),
            ToGb(0),
            ToGb(totalSize)));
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

    private static long ParseBytes(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes) ? bytes : 0;

    private static string ToGb(long bytes)
    {
        var gigabytes = bytes / 1024.0 / 1024 / 1024;
        return gigabytes < 10
            ? gigabytes.ToString("F2", CultureInfo.InvariantCulture)
            : gigabytes.ToString("F1", CultureInfo.InvariantCulture);
    }
}
