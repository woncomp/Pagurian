#pragma warning disable GHCP001

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GitHub.Copilot.Rpc;
using Microsoft.UI.Reactor;
using Pagurian.Sdk;

namespace Pagurian.Modules.Copilot;

// Owns the module's dedicated usage SDK runtime. All SDK and CLI work runs on pool
// threads; immutable snapshots are published through Reactor's UI dispatcher.
// Refreshes and logins are each coalesced, and a shared gate serializes the two
// operations so account changes cannot race a quota read.
internal sealed class CopilotUsageService : ICopilotUsageSource
{
    private static readonly TimeSpan MaxScheduleWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OperationShutdownTimeout =
        TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ClientShutdownTimeout =
        TimeSpan.FromSeconds(3);

    private readonly object _sync = new();
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly CopilotUsageHistoryStore _history;
    private readonly Func<ICopilotUsageRuntime> _createClient;
    private readonly TimeProvider _clock;
    private readonly Func<TimeZoneInfo> _zone;
    private readonly Action<Action>? _dispatchOverride;
    private readonly Func<CancellationToken, Task>? _loginOverride;

    private CancellationTokenSource? _lifetime;
    private Action<Action>? _dispatch;
    private Logger? _log;
    private ICopilotUsageRuntime? _client;
    private Process? _loginProcess;
    private Task? _periodicTask;
    private Task? _refreshTask;
    private Task? _loginTask;
    private long _generation;
    private CopilotUsageState _state = CopilotUsageState.Initial;

    public CopilotUsageState State => Volatile.Read(ref _state);

    public event Action? Changed;

    public CopilotUsageService()
    {
        _createClient = () => new CopilotUsageRuntime(CopilotModule.CopilotRuntimePath);
        _clock = TimeProvider.System;
        _zone = ReadLocalZone;
        _history = new();
    }

    internal CopilotUsageService(
        Func<ICopilotUsageRuntime> createClient, TimeProvider clock,
        CopilotUsageHistoryStore history, Action<Action> dispatch,
        Func<CancellationToken, Task> login,
        Func<TimeZoneInfo>? zone = null)
    {
        _createClient = createClient;
        _clock = clock;
        _zone = zone ?? ReadLocalZone;
        _history = history;
        _dispatchOverride = dispatch;
        _loginOverride = login;
    }

    private static TimeZoneInfo ReadLocalZone()
    {
        TimeZoneInfo.ClearCachedData();
        return TimeZoneInfo.Local;
    }

    public void Start(Logger log) => Start(log, poll: true);

    internal void Start(Logger log, bool poll)
    {
        lock (_sync)
        {
            if (_lifetime is not null)
                return;

            if (_dispatchOverride is not null)
                _dispatch = _dispatchOverride;
            else
            {
                var dispatcher = ReactorApp.UIDispatcher
                    ?? throw new InvalidOperationException(
                        "The Reactor UI dispatcher is unavailable.");
                _dispatch = action => dispatcher.TryEnqueue(() => action());
            }
            _log = log;
            _lifetime = new CancellationTokenSource();
            Volatile.Write(ref _state, CopilotUsageState.Initial);

            var generation = ++_generation;
            var token = _lifetime.Token;
            if (poll)
                _periodicTask = Task.Run(
                    () => RunPeriodicAsync(generation, token),
                    CancellationToken.None);
        }
    }

    public void Shutdown()
    {
        CancellationTokenSource? lifetime;
        Task[] tasks;
        Process? loginProcess;

        lock (_sync)
        {
            lifetime = _lifetime;
            if (lifetime is null)
                return;

            _lifetime = null;
            ++_generation;
            loginProcess = _loginProcess;
            tasks = new[] { _periodicTask, _refreshTask, _loginTask }
                .Where(task => task is not null)
                .Cast<Task>()
                .Distinct()
                .ToArray();
        }

        lifetime.Cancel();
        TryTerminate(loginProcess);

        var operations = Task.WhenAll(tasks);
        var operationsStopped = WaitForShutdown(
            operations,
            OperationShutdownTimeout);
        if (!operationsStopped)
        {
            _log?.Warn(
                "Copilot usage operations did not stop after cancellation; " +
                "forcing the SDK runtime to stop.");
            ForceStopClientForShutdown();
            if (!WaitForShutdown(operations, ClientShutdownTimeout))
            {
                ForceStopClientForShutdown();
                _log?.Warn(
                    "Copilot usage operations remained active during shutdown.");
            }
        }
        else
        {
            StopClientForShutdown();
        }

        lifetime.Dispose();
        lock (_sync)
        {
            _periodicTask = null;
            _refreshTask = null;
            _loginTask = null;
            _loginProcess = null;
            _dispatch = null;
            _log = null;
        }
    }

    public void Refresh() => _ = RequestRefreshAsync();

    public void Login() => _ = RequestLoginAsync();

    private async Task RunPeriodicAsync(long generation, CancellationToken token)
    {
        try
        {
            await RequestRefreshAsync().ConfigureAwait(false);
            var cursor = _clock.GetUtcNow();
            while (!token.IsCancellationRequested && IsCurrent(generation))
            {
                var target = NextScheduledRefreshUtc(
                    cursor, _zone(), State.Usage.PremiumInteractions?.ResetDate);
                var now = _clock.GetUtcNow();
                if (now < target)
                {
                    var wait = target - now;
                    if (wait > MaxScheduleWait)
                        wait = MaxScheduleWait;
                    await Task.Delay(wait, _clock, token).ConfigureAwait(false);
                    continue;
                }

                if (!IsCurrent(generation))
                    return;

                await RequestRefreshAsync().ConfigureAwait(false);
                var completedAt = _clock.GetUtcNow();
                cursor = completedAt > target ? completedAt : target;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    internal static DateTimeOffset NextScheduledRefreshUtc(
        DateTimeOffset afterUtc,
        TimeZoneInfo zone,
        DateTimeOffset? cycleResetUtc)
    {
        var utcAfter = afterUtc.ToUniversalTime();
        var bestUtc = utcAfter.AddHours(2);
        var localAfter = TimeZoneInfo.ConvertTime(utcAfter, zone);
        var baseDate = DateOnly.FromDateTime(localAfter.DateTime);

        for (var dayOffset = 0; dayOffset <= 1; dayOffset++)
        {
            var date = baseDate.AddDays(dayOffset);
            for (var hour = 0; hour < 24; hour++)
            {
                AddLocalSlot(date, hour, 1, zone, utcAfter, ref bestUtc);
                AddLocalSlot(date, hour, 31, zone, utcAfter, ref bestUtc);
            }
            AddLocalSlot(date, 23, 59, zone, utcAfter, ref bestUtc);
        }

        var effectiveReset = cycleResetUtc is { } reset && reset > utcAfter
            ? reset.ToUniversalTime()
            : CopilotUsageNormalizer.DefaultNextResetUtc(utcAfter);
        var preResetUtc = effectiveReset.AddMinutes(-1);
        if (preResetUtc > utcAfter && preResetUtc < bestUtc)
            bestUtc = preResetUtc;

        return bestUtc;
    }

    private static void AddLocalSlot(
        DateOnly date,
        int hour,
        int minute,
        TimeZoneInfo zone,
        DateTimeOffset afterUtc,
        ref DateTimeOffset bestUtc)
    {
        var local = new DateTime(
            date.Year, date.Month, date.Day, hour, minute, 0, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
            return;
        if (zone.IsAmbiguousTime(local))
        {
            foreach (var offset in zone.GetAmbiguousTimeOffsets(local))
            {
                var candidate = new DateTimeOffset(local, offset).ToUniversalTime();
                if (candidate > afterUtc && candidate < bestUtc)
                    bestUtc = candidate;
            }
            return;
        }

        var instant = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
        if (instant > afterUtc && instant < bestUtc)
            bestUtc = instant;
    }

    internal Task RequestRefreshAsync()
    {
        lock (_sync)
        {
            if (_lifetime is null)
                return Task.CompletedTask;
            if (_loginTask is { IsCompleted: false })
                return _loginTask;
            if (_refreshTask is { IsCompleted: false })
                return _refreshTask;

            var generation = _generation;
            var token = _lifetime.Token;
            var task = Task.Run(
                () => RefreshOperationAsync(generation, token),
                CancellationToken.None);
            _refreshTask = task;
            _ = task.ContinueWith(
                _ =>
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_refreshTask, task))
                            _refreshTask = null;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return task;
        }
    }

    internal Task RequestLoginAsync()
    {
        lock (_sync)
        {
            if (_lifetime is null)
                return Task.CompletedTask;
            if (_loginTask is { IsCompleted: false })
                return _loginTask;

            var generation = _generation;
            var token = _lifetime.Token;
            var task = Task.Run(
                () => LoginOperationAsync(generation, token),
                CancellationToken.None);
            _loginTask = task;
            _ = task.ContinueWith(
                _ =>
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_loginTask, task))
                            _loginTask = null;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return task;
        }
    }

    private async Task RefreshOperationAsync(
        long generation,
        CancellationToken token)
    {
        var entered = false;
        try
        {
            await _operationGate.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            Publish(generation, state => state.BeginRefresh());
            await RefreshClientStateAsync(
                    generation,
                    token,
                    finishLogin: false)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportFailure(generation, error, finishLogin: false);
        }
        finally
        {
            if (entered)
                _operationGate.Release();
        }
    }

    private async Task LoginOperationAsync(
        long generation,
        CancellationToken token)
    {
        var entered = false;
        try
        {
            await _operationGate.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            Publish(generation, state => state.BeginLogin());

            // Drain any lingering failed-stop runtime before launching the
            // official CLI sign-in flow and reading the new account state.
            await StopClientAsync(token).ConfigureAwait(false);
            await (_loginOverride is null
                ? RunOfficialLoginAsync(token)
                : _loginOverride(token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await RefreshClientStateAsync(
                    generation,
                    token,
                    finishLogin: true)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ReportFailure(generation, error, finishLogin: true);
        }
        finally
        {
            if (entered)
                _operationGate.Release();
        }
    }

    private async Task RefreshClientStateAsync(
        long generation,
        CancellationToken token,
        bool finishLogin)
    {
        var (auth, readStartedAt, quota) = await ReadWithTransientClientAsync(
            token,
            authenticatedAccount => Publish(
                generation, state => state.WithAccount(authenticatedAccount)))
            .ConfigureAwait(false);
        var account = auth.Account;
        var refreshedAt = _clock.GetUtcNow();

        if (!auth.IsAuthenticated)
        {
            Publish(
                generation,
                state => state.CompleteUnauthenticated(
                    account,
                    auth.StatusMessage,
                    refreshedAt,
                    finishLogin));
            return;
        }

        var premium = NormalizePremiumInteractions(quota);
        if (premium?.ResetDate is { } reset && readStartedAt < reset.AddMonths(-1))
        {
            // A request spanning reset can normalize into the next fallback
            // cycle. Read once more *after* the boundary with a fresh short-lived
            // runtime inside the existing serialized operation.
            _log?.Info("Copilot usage runtime retry reason=cycle-boundary.");
            (auth, readStartedAt, quota) = await ReadWithTransientClientAsync(token)
                .ConfigureAwait(false);
            if (!auth.IsAuthenticated || auth.Account.Login != account.Login ||
                auth.Account.Host != account.Host)
                throw new InvalidOperationException(
                    "The Copilot account changed while refreshing the usage cycle. Retry.");
            premium = NormalizePremiumInteractions(quota);
            if (premium?.ResetDate is { } nextReset && readStartedAt < nextReset.AddMonths(-1))
                throw new InvalidDataException("Copilot quota still predates its usage cycle after retry.");
        }
        token.ThrowIfCancellationRequested();
        var usage = new CopilotUsageSnapshot(
            premium is null ? null : premium with { ReadStartedAt = readStartedAt });
        CopilotUsageHistoryState history;
        try
        {
            history = premium is null
                ? _history.Read(account)
                : _history.Record(account, premium, _clock.GetUtcNow());
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException)
        {
            _log?.Warn($"Copilot usage history unavailable ({Describe(error)}).");
            history = CopilotUsageHistoryState.Empty with
            {
                Error = "Usage history could not be read or saved. Check the Pagurian log.",
            };
        }

        Publish(
            generation,
            state => state.Complete(
                account,
                usage,
                _clock.GetUtcNow(),
                finishLogin,
                history));
    }

    private async Task<(
        CopilotUsageAuthentication Auth,
        DateTimeOffset ReadStartedAt,
        IDictionary<string, AccountQuotaSnapshot>? Quota)> ReadWithTransientClientAsync(
        CancellationToken token,
        Action<CopilotUsageAccount>? onAuthenticated = null)
    {
        await StopClientAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        var client = _createClient();
        lock (_sync)
            _client = client;

        var stopAttempted = false;
        try
        {
            await client.StartAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var auth = await client.GetAuthStatusAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!auth.IsAuthenticated)
            {
                stopAttempted = true;
                await StopClientAsync(token).ConfigureAwait(false);
                return (auth, default, null);
            }

            onAuthenticated?.Invoke(auth.Account);
            var readStartedAt = _clock.GetUtcNow();
            var quota = await client.GetQuotaAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            stopAttempted = true;
            await StopClientAsync(token).ConfigureAwait(false);
            return (auth, readStartedAt, quota);
        }
        finally
        {
            if (!stopAttempted)
            {
                try
                {
                    await StopClientAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    _log?.Warn(
                        "Copilot SDK cleanup after refresh failure did not complete " +
                        $"({Describe(cleanupError)}).");
                }
            }
        }
    }

    private async Task RunOfficialLoginAsync(CancellationToken token)
    {
        var cliPath = FindOfficialCopilotCli();

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = cliPath,
                WorkingDirectory = Path.GetDirectoryName(cliPath),
                UseShellExecute = true,
            },
        };
        process.StartInfo.ArgumentList.Add("login");

        lock (_sync)
            _loginProcess = process;

        try
        {
            token.ThrowIfCancellationRequested();
            if (!process.Start())
                throw new InvalidOperationException("GitHub Copilot CLI did not start.");

            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"GitHub Copilot CLI login exited with code {process.ExitCode}.");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            TryTerminate(process);
            throw;
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_loginProcess, process))
                    _loginProcess = null;
            }
        }
    }

    private static string FindOfficialCopilotCli()
    {
        var bundledRuntimeDirectory = Path.GetDirectoryName(
            Path.GetFullPath(CopilotModule.CopilotRuntimePath));
        var path = Environment.GetEnvironmentVariable("PATH");
        var commandExtensions = CopilotCommandExtensions();

        foreach (var entry in (path ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = Environment.ExpandEnvironmentVariables(
                entry.Trim().Trim('"'));
            if (string.IsNullOrWhiteSpace(directory))
                continue;

            foreach (var extension in commandExtensions)
            {
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(
                        Path.Combine(directory, "copilot" + extension));
                }
                catch (Exception error) when (
                    error is ArgumentException or NotSupportedException or
                        PathTooLongException)
                {
                    continue;
                }

                if (!File.Exists(candidate))
                    continue;
                if (string.Equals(
                        Path.GetDirectoryName(candidate),
                        bundledRuntimeDirectory,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return candidate;
            }
        }

        throw new FileNotFoundException(
            "The official GitHub Copilot CLI is not installed or is not " +
            "available on PATH. Install it, restart Pagurian, and try again.");
    }

    private static IReadOnlyList<string> CopilotCommandExtensions()
    {
        var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(extension => extension.Trim())
            .Where(extension =>
                extension.Equals(".EXE", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".CMD", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".BAT", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!extensions.Contains(".exe", StringComparer.OrdinalIgnoreCase))
            extensions.Insert(0, ".exe");
        if (!extensions.Contains(".cmd", StringComparer.OrdinalIgnoreCase))
            extensions.Add(".cmd");

        return extensions;
    }

    private async Task StopClientAsync(CancellationToken token)
    {
        ICopilotUsageRuntime? client;
        lock (_sync)
            client = _client;
        if (client is null)
            return;

        await DisposeClientAsync(client, token).ConfigureAwait(false);
        lock (_sync)
        {
            if (ReferenceEquals(_client, client))
                _client = null;
        }
        token.ThrowIfCancellationRequested();
    }

    private void StopClientForShutdown()
    {
        var client = DetachClient();
        if (client is null)
            return;

        var gracefulStop = Task.Run(
            async () => await client.StopAsync().ConfigureAwait(false));
        var gracefulCompleted = WaitForShutdown(
            gracefulStop,
            ClientShutdownTimeout);
        if (!gracefulCompleted || gracefulStop.IsFaulted)
        {
            _log?.Warn(
                "Copilot SDK graceful shutdown did not complete; forcing stop.");
            ForceStopClientForShutdown(client);
            return;
        }

        client.Dispose();
    }

    private void ForceStopClientForShutdown() =>
        ForceStopClientForShutdown(DetachClient());

    private void ForceStopClientForShutdown(ICopilotUsageRuntime? client)
    {
        if (client is null)
            return;

        var forceStop = Task.Run(
            async () => await client.ForceStopAsync().ConfigureAwait(false));
        if (!WaitForShutdown(forceStop, ClientShutdownTimeout))
        {
            _log?.Warn(
                "Copilot SDK forced shutdown did not complete before exit.");
            return;
        }

        try
        {
            client.Dispose();
        }
        catch (Exception error)
        {
            _log?.Warn(
                "Copilot SDK disposal failed during shutdown " +
                $"({Describe(error)}).");
        }
    }

    private ICopilotUsageRuntime? DetachClient()
    {
        lock (_sync)
        {
            var client = _client;
            _client = null;
            return client;
        }
    }

    private static bool WaitForShutdown(Task task, TimeSpan timeout)
    {
        try
        {
            return task.Wait(timeout);
        }
        catch
        {
            // Operation bodies normally consume failures. A completed faulted
            // task is still stopped and must not block process shutdown.
            return true;
        }
    }

    private async Task DisposeClientAsync(
        ICopilotUsageRuntime client,
        CancellationToken token = default)
    {
        try
        {
            await client.StopAsync()
                .WaitAsync(ClientShutdownTimeout, token)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _log?.Warn(
                "Copilot SDK graceful shutdown failed; forcing stop " +
                $"({Describe(error)}).");
            try
            {
                await client.ForceStopAsync()
                    .WaitAsync(ClientShutdownTimeout)
                    .ConfigureAwait(false);
            }
            catch (Exception forceError)
            {
                _log?.Warn(
                    "Copilot SDK forced shutdown failed " +
                    $"({Describe(forceError)}).");
                throw;
            }
        }
        client.Dispose();
    }

    private CopilotUsageQuota? NormalizePremiumInteractions(
        IDictionary<string, AccountQuotaSnapshot>? snapshots)
    {
        if (snapshots is null ||
            !snapshots.TryGetValue("premium_interactions", out var snapshot) ||
            snapshot is null)
        {
            _log?.Info("Copilot premium_interactions quota unavailable.");
            return null;
        }

        var normalized = CopilotUsageNormalizer.Normalize(
            snapshot.EntitlementRequests,
            snapshot.IsUnlimitedEntitlement,
            snapshot.UsedRequests,
            snapshot.RemainingPercentage,
            snapshot.ResetDate,
            _clock.GetUtcNow());
        _log?.Info(
            "Copilot premium_interactions resetDate=" +
            (snapshot.ResetDate?.ToString("O", CultureInfo.InvariantCulture) ?? "<null>") +
            " used=" + snapshot.UsedRequests.ToString(CultureInfo.InvariantCulture) +
            " entitlement=" + snapshot.EntitlementRequests.ToString(CultureInfo.InvariantCulture) +
            " remainingPercentage=" + snapshot.RemainingPercentage.ToString("G", CultureInfo.InvariantCulture) +
            " normalizedUsedPercentage=" + (normalized.UsedPercentage?.ToString("G", CultureInfo.InvariantCulture) ?? "<null>") +
            " resetEstimated=" + normalized.ResetIsEstimated);
        return normalized;
    }

    private void ReportFailure(
        long generation,
        Exception error,
        bool finishLogin)
    {
        var message = Describe(error);
        _log?.Warn($"Copilot usage refresh failed ({message}).");
        Publish(
            generation,
            state => state.Fail(
                $"Copilot usage is unavailable. {message}",
                finishLogin));
    }

    private void Publish(
        long generation,
        Func<CopilotUsageState, CopilotUsageState> update)
    {
        Action<Action>? dispatch;
        lock (_sync)
            dispatch = _dispatch;

        dispatch?.Invoke(() =>
        {
            if (!IsCurrent(generation))
                return;

            Volatile.Write(ref _state, update(State));
            Changed?.Invoke();
        });
    }

    private bool IsCurrent(long generation)
    {
        lock (_sync)
            return _lifetime is not null && _generation == generation;
    }

    private static void TryTerminate(Process? process)
    {
        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }

    private static string Describe(Exception error)
    {
        var message = error.Message
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        if (message.Length > 240)
            message = message[..240] + "…";
        return string.IsNullOrEmpty(message)
            ? error.GetType().Name
            : message;
    }
}

#pragma warning restore GHCP001
