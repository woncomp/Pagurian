namespace Pagurian.Modules.Copilot;

internal sealed record CopilotUsageHistoryCell(
    DateOnly Date, double? Used, double? PercentOfEntitlement, bool Estimated,
    double? StartUsed = null, bool StartEstimated = false);

internal sealed record CopilotUsageHistoryProjection(
    IReadOnlyList<CopilotUsageHistoryCell> Days, DateOnly Today, string? Error);

internal static class CopilotUsageHistoryCalculator
{
    internal const int DaysPerPage = 20;
    internal const int PageCount = 3;
    internal const int HistoryDays = DaysPerPage * PageCount;
    internal const long FallbackEntitlement = 75_000;

    private sealed record LocalSample(
        DateOnly Date, int Hour, TimeSpan Offset, int Minute,
        DateTimeOffset SampledAt, long Used);

    private sealed record HourBucket(
        DateOnly Date, int Hour, TimeSpan Offset,
        LocalSample First, LocalSample Last)
    {
        public bool HasWrapUp => Last.Minute == 59;
    }

    internal static CopilotUsageHistoryProjection Calculate(
        CopilotUsageHistoryState history, CopilotUsageSettings settings,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var first = today.AddDays(1 - HistoryDays);
        var values = new Dictionary<DateOnly, CopilotUsageHistoryCell>();

        foreach (var cycle in history.Cycles.OrderBy(cycle => cycle.Start))
        {
            var hours = GroupHours(cycle.Samples, today, zone);
            if (hours.Count == 0) continue;
            var entitlement = cycle.Entitlement ?? FallbackEntitlement;
            var effectiveStart = (double)hours[0].First.Used;
            var startInvalidated = false;

            for (var i = 0; i < hours.Count; i++)
            {
                var hour = hours[i];
                var next = i + 1 < hours.Count ? hours[i + 1] : null;
                if (next is null)
                {
                    if (startInvalidated && hour.First.SampledAt == hour.Last.SampledAt)
                        values.TryAdd(hour.Date, new(hour.Date, null, null, false, effectiveStart));
                    else
                        RecordSpan(values, hour.Date, effectiveStart, hour.Last.Used, entitlement);
                    continue;
                }

                if (next.Date.DayNumber - hour.Date.DayNumber <= 1)
                {
                    var endUsed = (double)(hour.HasWrapUp ? hour.Last.Used : next.First.Used);
                    startInvalidated = !RecordSpan(
                        values, hour.Date, effectiveStart, endUsed, entitlement);
                    effectiveStart = endUsed;
                    continue;
                }

                if (!(startInvalidated && hour.First.SampledAt == hour.Last.SampledAt))
                    RecordSpan(values, hour.Date, effectiveStart, hour.Last.Used, entitlement);

                if (next.First.SampledAt > hour.Last.SampledAt &&
                    next.First.Used >= hour.Last.Used)
                {
                    var workdays = new List<DateOnly>();
                    for (var number = hour.Date.DayNumber + 1; number < next.Date.DayNumber; number++)
                    {
                        var date = DateOnly.FromDayNumber(number);
                        if (settings.IsWorkday(date))
                            workdays.Add(date);
                    }
                    if (workdays.Count > 0)
                    {
                        var amount = (next.First.Used - (double)hour.Last.Used) / workdays.Count;
                        for (var day = 0; day < workdays.Count; day++)
                            Add(values, workdays[day], amount, entitlement, estimated: true,
                                hour.Last.Used + day * amount);
                    }
                }

                effectiveStart = next.First.Used;
                startInvalidated = false;
            }
        }

        var days = new List<CopilotUsageHistoryCell>(HistoryDays);
        for (var i = 0; i < HistoryDays; i++)
        {
            var date = first.AddDays(i);
            days.Add(values.TryGetValue(date, out var value)
                ? value
                : new(date, null, null, false));
        }
        return new(days, today, history.Error);
    }

    private static List<HourBucket> GroupHours(
        IReadOnlyList<CopilotUsageHistorySample> samples,
        DateOnly today,
        TimeZoneInfo zone)
    {
        var hours = new List<HourBucket>();
        foreach (var sample in samples.OrderBy(entry => entry.SampledAt))
        {
            var local = TimeZoneInfo.ConvertTime(sample.SampledAt, zone);
            var date = DateOnly.FromDateTime(local.DateTime);
            if (date > today) continue;
            var projected = new LocalSample(
                date, local.Hour, local.Offset, local.Minute, sample.SampledAt, sample.Used);
            if (hours.Count > 0 &&
                hours[^1] is var current &&
                current.Date == projected.Date &&
                current.Hour == projected.Hour &&
                current.Offset == projected.Offset)
            {
                hours[^1] = current with { Last = projected };
            }
            else
            {
                hours.Add(new(projected.Date, projected.Hour, projected.Offset, projected, projected));
            }
        }
        return hours;
    }

    private static bool RecordSpan(
        Dictionary<DateOnly, CopilotUsageHistoryCell> values,
        DateOnly date, double startUsed, double endUsed, long entitlement)
    {
        if (endUsed >= startUsed)
        {
            Add(values, date, endUsed - startUsed, entitlement, estimated: false, startUsed);
            return true;
        }

        values.TryAdd(date, new(date, null, null, false, startUsed));
        return false;
    }

    private static void Add(
        Dictionary<DateOnly, CopilotUsageHistoryCell> values,
        DateOnly date, double used, long entitlement, bool estimated, double startUsed)
    {
        var percentage = used / entitlement * 100;
        if (values.TryGetValue(date, out var current))
        {
            values[date] = current with
            {
                Used = current.Used.GetValueOrDefault() + used,
                PercentOfEntitlement = current.PercentOfEntitlement.GetValueOrDefault() + percentage,
                Estimated = current.Estimated || estimated,
            };
        }
        else
            values[date] = new(date, used, percentage, estimated, startUsed, estimated);
    }
}
