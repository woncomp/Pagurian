using System.Globalization;

namespace Pagurian;

// One append-only file per local calendar day, `pagurian-YYYY-MM-DD.log`, with
// date-based retention. Files never split on size. Retention removes only files
// matching that exact name pattern, so other files in the directory (the legacy
// pagurian.log, running.state, config) are never touched.
internal sealed class DailyLogFile(string directory, int retentionDays, Func<DateTime>? clock = null)
{
    private const string Prefix = "pagurian-";
    private const string Extension = ".log";
    private const string DateFormat = "yyyy-MM-dd";

    private readonly object gate = new();
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    private DateTime lastSweep = DateTime.MinValue;

    internal string PathFor(DateTime date) =>
        Path.Combine(directory, Prefix + date.ToString(DateFormat, CultureInfo.InvariantCulture) + Extension);

    internal void Append(string line)
    {
        lock (gate)
        {
            var today = now().Date;
            Directory.CreateDirectory(directory);
            // Queued lines are written after they are stamped, so file a line under
            // its own timestamp's day rather than the day the write happens.
            File.AppendAllText(PathFor(DateOf(line) ?? today), line + Environment.NewLine);
            if (today != lastSweep)
            {
                lastSweep = today;
                Sweep(today);
            }
        }
    }

    // Lines begin with an ISO 8601 timestamp (`DateTimeOffset.ToString("O")`).
    private static DateTime? DateOf(string line) =>
        line.Length >= DateFormat.Length && TryParseDate(line.AsSpan(0, DateFormat.Length), out var date) ? date : null;

    private static bool TryParseDate(ReadOnlySpan<char> text, out DateTime date) =>
        DateTime.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    // Keeps `retentionDays` days of files, today included. Runs on the first write
    // of each day (and of each process), never per line; failures are skipped and
    // retried on the next sweep.
    private void Sweep(DateTime today)
    {
        var oldest = today.AddDays(1 - retentionDays);
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, Prefix + "*" + Extension))
            {
                var name = Path.GetFileName(path);
                if (!name.EndsWith(Extension, StringComparison.Ordinal) ||
                    name.Length != Prefix.Length + DateFormat.Length + Extension.Length ||
                    !TryParseDate(name.AsSpan(Prefix.Length, DateFormat.Length), out var date) ||
                    date >= oldest)
                    continue;
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // In use by another instance, or read-only; the next sweep retries.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retention is best-effort and must never break logging.
        }
    }
}
