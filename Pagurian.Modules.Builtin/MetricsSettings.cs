using System.Text.Json;

namespace Pagurian.Modules.Builtin;

static class MetricsSettings
{
    public const int DefaultCpuTopProcesses = 5;
    public const int DefaultMemoryTopProcesses = 10;
    public const int MinTopProcesses = 1;
    public const int MaxTopProcesses = 20;

    public static int TopProcesses(JsonElement? settings, int defaultTopProcesses)
    {
        if (settings is { ValueKind: JsonValueKind.Object } value &&
            value.TryGetProperty("topProcesses", out var count) &&
            count.ValueKind == JsonValueKind.Number &&
            count.TryGetInt32(out var configured))
        {
            return Math.Clamp(configured, MinTopProcesses, MaxTopProcesses);
        }
        return defaultTopProcesses;
    }

    public static JsonElement Write(int topProcesses) =>
        JsonSerializer.SerializeToElement(new
        {
            topProcesses = Math.Clamp(
                topProcesses,
                MinTopProcesses,
                MaxTopProcesses),
        });
}
