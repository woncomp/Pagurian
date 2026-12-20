using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pagurian.Modules.Copilot;

internal sealed record CopilotUsageHistorySample(
    DateTimeOffset SampledAt, long Used);

internal sealed record CopilotUsageHistoryCycle(
    DateTimeOffset Start, DateTimeOffset Reset, long? Entitlement,
    List<CopilotUsageHistorySample> Samples);

internal sealed record CopilotUsageHistoryState(
    IReadOnlyList<CopilotUsageHistoryCycle> Cycles, string? Error = null)
{
    public static CopilotUsageHistoryState Empty { get; } = new([]);
}

internal sealed class CopilotUsageHistoryStore
{
    private const int CurrentVersion = 2;
    private sealed record Document(int Version, List<CopilotUsageHistoryCycle> Cycles);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _directory;

    internal CopilotUsageHistoryStore(string? directory = null) =>
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Pagurian", "Copilot");

    internal string PathFor(CopilotUsageAccount account)
    {
        if (string.IsNullOrWhiteSpace(account.Login) || string.IsNullOrWhiteSpace(account.Host))
            throw new InvalidDataException("The authenticated account has no login or host for usage history.");
        var identity = account.Host.Trim().ToUpperInvariant() + "\0" +
            account.Login.Trim().ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(_directory, $"usage-history-v2-{hash}.json");
    }

    internal CopilotUsageHistoryState Read(CopilotUsageAccount account)
    {
        var path = PathFor(account);
        if (!File.Exists(path))
            return CopilotUsageHistoryState.Empty;
        var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), JsonOptions);
        if (document is not { Version: CurrentVersion, Cycles: not null })
            throw new InvalidDataException("The Copilot usage history file has an unsupported format.");
        Validate(document.Cycles);
        return new(document.Cycles);
    }

    internal CopilotUsageHistoryState Record(
        CopilotUsageAccount account, CopilotUsageQuota quota, DateTimeOffset sampledAt)
    {
        var path = PathFor(account);
        var history = Read(account);
        var reset = quota.ResetDate;
        if (reset is null || reset <= sampledAt || quota.UsedRequests < 0)
            throw new InvalidDataException("The quota has no valid current cycle for usage history.");
        var start = reset.Value.AddMonths(-1);
        if (sampledAt < start)
            throw new InvalidDataException("The quota predates its current usage cycle.");
        var cycles = history.Cycles.ToList();
        var index = cycles.FindIndex(cycle => cycle.Reset == reset);
        var cycle = index < 0
            ? new CopilotUsageHistoryCycle(start, reset.Value, null, [])
            : cycles[index];
        if (cycle.Start != start)
            throw new InvalidDataException("The usage history contains conflicting cycle boundaries.");

        var samples = cycle.Samples.ToList();
        var sample = new CopilotUsageHistorySample(sampledAt, quota.UsedRequests);
        var sampleIndex = samples.FindIndex(entry => entry.SampledAt == sampledAt);
        if (sampleIndex >= 0)
            samples[sampleIndex] = sample;
        else
        {
            var insertIndex = samples.FindIndex(entry => entry.SampledAt > sampledAt);
            if (insertIndex < 0)
                samples.Add(sample);
            else
                samples.Insert(insertIndex, sample);
        }

        var entitlement = quota.IsUnlimited || quota.EntitlementRequests <= 0
            ? cycle.Entitlement
            : quota.EntitlementRequests;
        var updated = cycle with { Entitlement = entitlement, Samples = samples };
        if (index < 0) cycles.Add(updated);
        else cycles[index] = updated;
        Validate(cycles);

        Directory.CreateDirectory(_directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
        try
        {
            File.WriteAllText(
                temporary,
                JsonSerializer.Serialize(new Document(CurrentVersion, cycles), JsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
        return new(cycles);
    }

    private static void Validate(List<CopilotUsageHistoryCycle> cycles)
    {
        var resets = new HashSet<DateTimeOffset>();
        foreach (var cycle in cycles)
        {
            if (cycle is null || cycle.Samples is null ||
                (cycle.Reset.Year == 1 && cycle.Reset.Month == 1) ||
                cycle.Reset <= cycle.Start ||
                cycle.Start != cycle.Reset.AddMonths(-1) ||
                !resets.Add(cycle.Reset) ||
                cycle.Entitlement is <= 0)
                throw new InvalidDataException("The Copilot usage history contains an invalid cycle.");
            DateTimeOffset? previous = null;
            foreach (var sample in cycle.Samples)
            {
                if (sample is null ||
                    (previous is { } prior && sample.SampledAt <= prior) ||
                    sample.SampledAt < cycle.Start ||
                    sample.SampledAt >= cycle.Reset ||
                    sample.Used < 0)
                    throw new InvalidDataException("The Copilot usage history contains an invalid sample.");
                previous = sample.SampledAt;
            }
        }
    }
}
