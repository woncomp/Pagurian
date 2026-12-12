using System.Diagnostics;
using System.Reflection;
using Pagurian;

if (args.Length > 0)
{
    return RunChild(args);
}

var tempRoot = Path.Combine(Path.GetTempPath(), $"Pagurian.SingleInstance.{Guid.NewGuid():N}");
Directory.CreateDirectory(tempRoot);
try
{
    var mutexName = $@"Local\Pagurian.Test.{Guid.NewGuid():N}";
    using (var guard = SingleInstanceGuard.TryAcquire(mutexName, TimeSpan.Zero))
        Check(guard is not null, "first acquisition succeeds");

    using (var guard = SingleInstanceGuard.TryAcquire(mutexName, TimeSpan.Zero))
        Check(guard is not null, "mutex can be acquired after disposal");

    mutexName = $@"Local\Pagurian.Test.{Guid.NewGuid():N}";
    var competingReady = Path.Combine(tempRoot, $"ready-{Guid.NewGuid():N}");
    var competingHolder = StartChild("hold", mutexName, competingReady);
    try
    {
        WaitForMarker(competingReady);
        var timer = Stopwatch.StartNew();
        using var guard = SingleInstanceGuard.TryAcquire(mutexName, TimeSpan.FromMilliseconds(250));
        Check(guard is null, "contender cannot acquire a held mutex");
        Check(timer.Elapsed >= TimeSpan.FromMilliseconds(150), "contender waits for the configured timeout");
    }
    finally
    {
        if (!competingHolder.HasExited)
            competingHolder.Kill();
        WaitForExit(competingHolder, expectSuccess: false);
        competingHolder.Dispose();
    }

    mutexName = $@"Local\Pagurian.Test.{Guid.NewGuid():N}";
    var releasingReady = Path.Combine(tempRoot, $"ready-{Guid.NewGuid():N}");
    using (var holder = StartChild("release", mutexName, releasingReady))
    {
        WaitForMarker(releasingReady);
        using var guard = SingleInstanceGuard.TryAcquire(mutexName, TimeSpan.FromSeconds(3));
        Check(guard is not null, "contender acquires after the holder releases during the wait");
        WaitForExit(holder);
    }

    mutexName = $@"Local\Pagurian.Test.{Guid.NewGuid():N}";
    var abandonedReady = Path.Combine(tempRoot, $"ready-{Guid.NewGuid():N}");
    var abandonedHolder = StartChild("hold", mutexName, abandonedReady);
    try
    {
        WaitForMarker(abandonedReady);
        abandonedHolder.Kill();
        WaitForExit(abandonedHolder, expectSuccess: false);
        using var guard = SingleInstanceGuard.TryAcquire(mutexName, TimeSpan.FromSeconds(1));
        Check(guard is not null, "abandoned mutex is treated as acquired");
    }
    finally
    {
        if (!abandonedHolder.HasExited)
            abandonedHolder.Kill();
        abandonedHolder.Dispose();
    }

    Console.WriteLine("All single-instance checks passed.");
    return 0;
}
finally
{
    Directory.Delete(tempRoot, recursive: true);
}

static int RunChild(string[] childArgs)
{
    var mode = childArgs[0];
    if (mode == "hold" && childArgs.Length == 3)
    {
        using var guard = SingleInstanceGuard.TryAcquire(childArgs[1], TimeSpan.Zero);
        if (guard is null)
            return 2;

        File.WriteAllText(childArgs[2], "ready");
        Thread.Sleep(Timeout.Infinite);
    }
    else if (mode == "release" && childArgs.Length == 3)
    {
        using (var guard = SingleInstanceGuard.TryAcquire(childArgs[1], TimeSpan.Zero))
        {
            if (guard is null)
                return 2;

            File.WriteAllText(childArgs[2], "ready");
            Thread.Sleep(300);
        }

        return 0;
    }

    return 3;
}

static Process StartChild(string mode, string mutexName, string readyPath)
{
    var processPath = Environment.ProcessPath
        ?? throw new InvalidOperationException("The current process path is unavailable.");
    var startInfo = new ProcessStartInfo(processPath)
    {
        UseShellExecute = false,
        CreateNoWindow = true
    };

    if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
    {
        startInfo.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    }

    startInfo.ArgumentList.Add(mode);
    startInfo.ArgumentList.Add(mutexName);
    startInfo.ArgumentList.Add(readyPath);
    return Process.Start(startInfo)
        ?? throw new InvalidOperationException("Could not start mutex-holder fixture process.");
}

static void WaitForMarker(string readyPath)
{
    var deadline = Stopwatch.StartNew();
    while (!File.Exists(readyPath))
    {
        if (deadline.Elapsed > TimeSpan.FromSeconds(10))
            throw new TimeoutException("Child process did not acquire the mutex in time.");
        Thread.Sleep(10);
    }
}

static void WaitForExit(Process process, bool expectSuccess = true)
{
    if (!process.WaitForExit(10_000))
        throw new TimeoutException("Child process did not exit in time.");
    Check(
        expectSuccess ? process.ExitCode == 0 : process.ExitCode != 0,
        expectSuccess
            ? $"child process exits successfully (exit code {process.ExitCode})"
            : "held child process exits after termination");
}

static void Check(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException($"FAILED: {description}");
    Console.WriteLine($"PASS: {description}");
}
