using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pagurian.Modules.Copilot;

internal enum CopilotUsageTrayStyle
{
    Pulse,
    Emoji,
}

// Only exceptions to Monday-Friday are persisted; dates never recur.
internal sealed class CopilotUsageSettings
{
    public const string PropertyName = "workdayOverrides";
    public const string TrayStylePropertyName = "trayStyle";
    private readonly Dictionary<DateOnly, bool> _overrides;
    public CopilotUsageTrayStyle TrayStyle { get; }
    public static CopilotUsageSettings Default { get; } = new([], CopilotUsageTrayStyle.Pulse);

    private CopilotUsageSettings(Dictionary<DateOnly, bool> overrides, CopilotUsageTrayStyle trayStyle)
    {
        _overrides = overrides;
        TrayStyle = trayStyle;
    }

    public static bool DefaultWorkday(DateOnly date) =>
        date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    public bool IsWorkday(DateOnly date) =>
        _overrides.TryGetValue(date, out var work) ? work : DefaultWorkday(date);

    public CopilotUsageSettings Toggle(DateOnly date)
    {
        var copy = new Dictionary<DateOnly, bool>(_overrides);
        var next = !IsWorkday(date);
        if (next == DefaultWorkday(date))
            copy.Remove(date);
        else
            copy[date] = next;
        return new(copy, TrayStyle);
    }

    public CopilotUsageSettings WithTrayStyle(CopilotUsageTrayStyle trayStyle) =>
        trayStyle == TrayStyle ? this : new(new Dictionary<DateOnly, bool>(_overrides), trayStyle);

    public static CopilotUsageSettings Read(JsonElement? settings, Action<string> warn)
    {
        if (settings is null || settings.Value.ValueKind == JsonValueKind.Null)
            return Default;
        if (settings.Value.ValueKind != JsonValueKind.Object)
        {
            warn("Copilot Usage settings must be an object; using weekday defaults.");
            return Default;
        }
        var trayStyle = ReadTrayStyle(settings.Value, warn);
        var result = new Dictionary<DateOnly, bool>();
        if (settings.Value.TryGetProperty(PropertyName, out var values))
        {
            if (values.ValueKind != JsonValueKind.Object)
            {
                warn("Copilot Usage workdayOverrides must be an object; using weekday defaults.");
            }
            else
            {
                foreach (var entry in values.EnumerateObject())
                {
                    if (!DateOnly.TryParseExact(entry.Name, "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                        entry.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        // Do not log arbitrary configuration content.
                        warn("Ignoring malformed Copilot Usage date override; expected ISO date and boolean.");
                        continue;
                    }
                    var work = entry.Value.GetBoolean();
                    result.Remove(date);
                    if (work != DefaultWorkday(date))
                        result[date] = work;
                }
            }
        }
        return new(result, trayStyle);
    }

    private static CopilotUsageTrayStyle ReadTrayStyle(JsonElement settings, Action<string> warn)
    {
        if (!settings.TryGetProperty(TrayStylePropertyName, out var value))
            return CopilotUsageTrayStyle.Pulse;
        if (value.ValueKind != JsonValueKind.String)
        {
            warn("Copilot Usage trayStyle must be a string; using pulse default.");
            return CopilotUsageTrayStyle.Pulse;
        }
        return value.GetString()?.ToLowerInvariant() switch
        {
            "pulse" => CopilotUsageTrayStyle.Pulse,
            "emoji" => CopilotUsageTrayStyle.Emoji,
            _ => InvalidTrayStyle(warn),
        };
    }

    private static CopilotUsageTrayStyle InvalidTrayStyle(Action<string> warn)
    {
        // Do not log arbitrary configuration content.
        warn("Ignoring unknown Copilot Usage trayStyle; expected pulse or emoji.");
        return CopilotUsageTrayStyle.Pulse;
    }

    public JsonElement Write(JsonElement? original)
    {
        var root = original is { ValueKind: JsonValueKind.Object } value
            ? JsonNode.Parse(value.GetRawText())!.AsObject()
            : new JsonObject();
        var overrides = new JsonObject();
        foreach (var (date, work) in _overrides.OrderBy(pair => pair.Key))
            overrides[date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] = work;
        root[PropertyName] = overrides;
        root[TrayStylePropertyName] = TrayStyle switch
        {
            CopilotUsageTrayStyle.Emoji => "emoji",
            _ => "pulse",
        };
        return JsonSerializer.SerializeToElement(root);
    }
}
