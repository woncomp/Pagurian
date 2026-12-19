using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Win32;

namespace Pagurian;

// Forensics for failures that no managed handler can observe. A stowed-exception
// fail-fast (CoreMessaging, 0xC000027B) bypasses AppDomain/XAML handlers and
// vectored exception handlers alike, so the process leaves no log line, only a
// WER report with an HRESULT. Two cheap signals survive:
//  - a run-state marker: the next start reports that the previous run did not
//    shut down cleanly and where WER left its dump (LocalDumps);
//  - FirstChanceException: the managed exception that became the failing
//    HRESULT is thrown before the fail-fast, so log it with its call site.
static class CrashDiagnostics
{
    private const long RepeatWindowMs = 10 * 60 * 1000;
    private const int MaxPerSecond = 50;

    private static readonly string StatePath = Path.Combine(
        Path.GetDirectoryName(PagurianLog.LogPath)!, "running.state");
    private static readonly Dictionary<string, long> LastLogged = new();
    private static long _second;
    private static int _inSecond;

    [ThreadStatic] private static bool _inHandler;

    public static void Initialize()
    {
        try { ReportPreviousRun(); }
        catch (Exception ex) { PagurianLog.HostError("crash diagnostics: previous-run check failed", ex); }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, $"{Environment.ProcessId} {StartTime():O}");
            AppDomain.CurrentDomain.ProcessExit += (_, _) => MarkCleanExit();
        }
        catch (Exception ex) { PagurianLog.HostError("crash diagnostics: run-state marker unavailable", ex); }
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
    }

    private static DateTimeOffset StartTime() => Process.GetCurrentProcess().StartTime;

    private static void MarkCleanExit()
    {
        try
        {
            if (File.ReadAllText(StatePath).StartsWith($"{Environment.ProcessId} ", StringComparison.Ordinal))
                File.Delete(StatePath);
        }
        catch
        {
            // Diagnostics must never prevent application exit.
        }
    }

    private static void ReportPreviousRun()
    {
        if (!File.Exists(StatePath))
            return;
        var parts = File.ReadAllText(StatePath).Split(' ', 2);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var pid) ||
            !DateTimeOffset.TryParse(parts[1], out var started) || pid == Environment.ProcessId)
            return;
        if (IsRunning(pid, started))
            return;
        var dump = FindDump(pid);
        PagurianLog.HostWarn($"previous run pid={pid} started={started:O} did not shut down cleanly; " +
            (dump != null
                ? $"crash dump: {dump} ({new FileInfo(dump).Length / (1024 * 1024)} MB)"
                : "no WER crash dump found (killed, logoff, power loss, or LocalDumps disabled)"));
    }

    private static bool IsRunning(int pid, DateTimeOffset started)
    {
        try { return Math.Abs((Process.GetProcessById(pid).StartTime - started).TotalSeconds) < 5; }
        catch (ArgumentException) { return false; }
    }

    // WER LocalDumps writes <image>.<pid>.dmp to the per-app DumpFolder, else
    // the machine-wide one, else %LOCALAPPDATA%\CrashDumps.
    private static string? FindDump(int pid)
    {
        const string root = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps";
        var image = Path.GetFileName(Environment.ProcessPath) ?? "Pagurian.exe";
        var folders = new[]
        {
            Registry.GetValue($@"{root}\{image}", "DumpFolder", null) as string,
            Registry.GetValue(root, "DumpFolder", null) as string,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps"),
        };
        return folders.Where(f => !string.IsNullOrEmpty(f))
            .Select(f => Path.Combine(f!, $"{image}.{pid}.dmp"))
            .FirstOrDefault(File.Exists);
    }

    // Logs each distinct (type, HRESULT, Pagurian call site) at most once per
    // 10 minutes, synchronously, so the line is on disk even if the process
    // fail-fasts moments later. The worker's async queue would lose it.
    private static void OnFirstChance(object? sender, FirstChanceExceptionEventArgs e)
    {
        if (_inHandler)
            return;
        _inHandler = true;
        try
        {
            long now = Environment.TickCount64;
            lock (LastLogged)
            {
                if (now / 1000 != _second) { _second = now / 1000; _inSecond = 0; }
                if (++_inSecond > MaxPerSecond)
                    return;
            }
            var ex = e.Exception;
            // The runtime's own exception-dispatch frames sit on top at throw time.
            var frames = new StackTrace(1, false).GetFrames()
                .Where(f => f.GetMethod()?.DeclaringType?.FullName?.StartsWith("System.Runtime.EH", StringComparison.Ordinal) != true)
                .ToArray();
            var site = CallSite(frames);
            var key = $"{ex.GetType().FullName}|{ex.HResult:X8}|{site}";
            lock (LastLogged)
            {
                if (LastLogged.TryGetValue(key, out var seen) && now - seen < RepeatWindowMs)
                    return;
                if (LastLogged.Count > 512)
                    LastLogged.Clear();
                LastLogged[key] = now;
            }
            var stack = string.Join(Environment.NewLine, frames.Take(12).Select(f => $"   at {f.GetMethod()?.DeclaringType?.FullName}.{f.GetMethod()?.Name}"));
            PagurianLog.Host($"first-chance {ex.GetType().FullName} hresult=0x{ex.HResult:X8} thread={Environment.CurrentManagedThreadId} " +
                $"at {site}: {ex.Message}{Environment.NewLine}{stack}");
        }
        catch
        {
            // Never throw from a first-chance handler.
        }
        finally { _inHandler = false; }
    }

    private static string CallSite(StackFrame[] frames)
    {
        foreach (var frame in frames)
            if (frame.GetMethod() is { DeclaringType.FullName: { } type } method && type.StartsWith("Pagurian", StringComparison.Ordinal))
                return $"{type}.{method.Name}";
        return frames.Length > 0 && frames[0].GetMethod() is { } top ? $"{top.DeclaringType?.FullName}.{top.Name}" : "unknown";
    }
}
