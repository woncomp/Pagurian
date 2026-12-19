namespace Pagurian;

// Exceptions must never escape a callback that WinRT or CoreMessaging invokes
// (DispatcherQueue work items, DispatcherQueueTimer ticks, XAML events). The
// managed exception becomes a failing HRESULT and CoreMessaging answers with a
// stowed-exception fail-fast (0xC000027B): no managed handler runs, WER only
// records the HRESULT, and the log just stops. Seen on 2026-11-06, 11-09 and
// 11-25 as E_UNEXPECTED from TrayWindowSession.OnFallback after a display
// change, which took the whole tray down.
internal static class CallbackGuard
{
    private static readonly Dictionary<string, int> Failures = new();

    internal static void Run(string where, Action action, Action<string>? log = null)
    {
        try { action(); }
        catch (Exception ex) { Report(where, ex, log); }
    }

    // A persistent fault repeats on every tick: keep the first few reports per
    // call site, then only every 100th.
    internal static void Report(string where, Exception ex, Action<string>? log = null)
    {
        int count;
        lock (Failures)
        {
            Failures.TryGetValue(where, out count);
            Failures[where] = ++count;
        }
        if (count > 5 && count % 100 != 0)
            return;
        var message = $"{where} failed (hresult=0x{ex.HResult:X8}, occurrence {count})";
        if (log != null) log($"{message}: {ex}");
        else PagurianLog.HostError(message, ex);
    }
}
