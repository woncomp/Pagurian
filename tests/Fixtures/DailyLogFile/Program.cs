using Pagurian;

var root = Path.Combine(Path.GetTempPath(), "pagurian-dailylog-" + Guid.NewGuid().ToString("N"));
try
{
    OneFilePerDayNamedByDate();
    LineIsFiledUnderItsOwnTimestampDay();
    FilesNeverSplitOnSize();
    RetentionKeepsThirtyDaysAndOnlyMatchingNames();
    SweepRunsOncePerDayAndToleratesLockedFiles();
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}
Console.WriteLine("Daily log file passed: per-day names, timestamp filing, no size split, 30-day retention, " +
    "name-pattern safety, once-per-day sweep and locked-file tolerance.");

string NewDirectory(string name) => Path.Combine(root, name);

static string[] Names(string directory) =>
    [.. Directory.GetFiles(directory).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

static string DayName(DateTime day) => $"pagurian-{day:yyyy-MM-dd}.log";

void OneFilePerDayNamedByDate()
{
    var directory = NewDirectory("per-day");
    var clock = new DateTime(2026, 11, 26, 9, 0, 0);
    var log = new DailyLogFile(directory, 30, () => clock);

    log.Append("2026-11-26T09:00:00.0000000+08:00 [INFO] [host] first");
    log.Append("2026-11-26T23:59:59.0000000+08:00 [INFO] [host] second");
    clock = new DateTime(2026, 11, 27, 0, 0, 1);
    log.Append("2026-11-27T00:00:01.0000000+08:00 [INFO] [host] third");

    Require(Names(directory).SequenceEqual(["pagurian-2026-11-26.log", "pagurian-2026-11-27.log"]),
        "Each day must get one file named pagurian-YYYY-MM-DD.log.");
    Require(File.ReadAllLines(log.PathFor(new DateTime(2026, 11, 26))).Length == 2,
        "Both lines of the first day must share its file.");
    Require(File.ReadAllLines(log.PathFor(new DateTime(2026, 11, 27))).Length == 1,
        "The next day must start a new file.");
}

void LineIsFiledUnderItsOwnTimestampDay()
{
    var directory = NewDirectory("timestamp-day");
    var clock = new DateTime(2026, 11, 26, 0, 0, 1);
    var log = new DailyLogFile(directory, 30, () => clock);

    // A queued line stamped before midnight but written just after it.
    log.Append("2026-11-25T23:59:59.9990000+08:00 [INFO] [tray] late");
    log.Append("not a timestamped line");

    Require(File.ReadAllLines(log.PathFor(new DateTime(2026, 11, 25))).Length == 1,
        "A line must be filed under the day of its own timestamp.");
    Require(File.ReadAllText(log.PathFor(new DateTime(2026, 11, 26))).StartsWith("not a timestamped line"),
        "A line without a timestamp must fall back to the current day.");
}

void FilesNeverSplitOnSize()
{
    var directory = NewDirectory("no-split");
    var clock = new DateTime(2026, 11, 26, 12, 0, 0);
    var log = new DailyLogFile(directory, 30, () => clock);
    var line = "2026-11-26T12:00:00.0000000+08:00 [INFO] [host] " + new string('x', 1000);

    for (int index = 0; index < 12_000; index++) log.Append(line);

    Require(Names(directory).SequenceEqual([DayName(clock)]), "A large day must stay in a single file.");
    Require(new FileInfo(log.PathFor(clock)).Length > 12_000_000, "The single file must hold every line.");
}

void RetentionKeepsThirtyDaysAndOnlyMatchingNames()
{
    var directory = NewDirectory("retention");
    Directory.CreateDirectory(directory);
    var today = new DateTime(2026, 11, 26);
    for (int age = 0; age <= 40; age++)
        File.WriteAllText(Path.Combine(directory, DayName(today.AddDays(-age))), "old");
    string[] unrelated =
    [
        "pagurian.log", "running.state", "config.json", "taskbar-diagnostics.log",
        "pagurian-2026-13-45.log", "pagurian-notadate.log", "pagurian-2026-01-01.log.bak",
        "pagurian-2026-01-01.logx", "other-2026-01-01.log",
    ];
    foreach (var name in unrelated) File.WriteAllText(Path.Combine(directory, name), "keep");

    new DailyLogFile(directory, 30, () => today.AddHours(8)).Append("2026-11-26T08:00:00.0000000+08:00 trigger");

    var names = Names(directory);
    Require(Enumerable.Range(0, 30).All(age => names.Contains(DayName(today.AddDays(-age)))),
        "Today and the 29 days before it must be retained.");
    Require(Enumerable.Range(30, 11).All(age => !names.Contains(DayName(today.AddDays(-age)))),
        "Files older than 30 days must be removed.");
    Require(unrelated.All(names.Contains), "Files outside the daily name pattern must never be removed.");
    Require(names.Length == 30 + unrelated.Length, "Retention removed or kept an unexpected file.");
}

void SweepRunsOncePerDayAndToleratesLockedFiles()
{
    var directory = NewDirectory("sweep-schedule");
    var clock = new DateTime(2026, 11, 26, 9, 0, 0);
    var log = new DailyLogFile(directory, 30, () => clock);
    var ancient = Path.Combine(directory, DayName(new DateTime(2026, 1, 1)));
    var locked = Path.Combine(directory, DayName(new DateTime(2026, 2, 2)));

    log.Append("2026-11-26T09:00:00.0000000+08:00 first write sweeps");
    File.WriteAllText(ancient, "old");
    File.WriteAllText(locked, "old");
    log.Append("2026-11-26T09:00:01.0000000+08:00 same day");
    Require(File.Exists(ancient), "Retention must not sweep on every line.");

    using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        clock = clock.AddDays(1);
        log.Append("2026-11-27T00:00:00.0000000+08:00 next day"); // must not throw on the locked file
        Require(!File.Exists(ancient), "The next day's first write must sweep expired files.");
        Require(File.Exists(locked), "A file in use must be left for a later sweep.");
        Require(File.Exists(log.PathFor(clock)), "Logging must continue while a sweep skips a locked file.");
    }

    clock = clock.AddDays(1);
    log.Append("2026-11-28T00:00:00.0000000+08:00 later day");
    Require(!File.Exists(locked), "A skipped file must be removed by a later sweep.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
