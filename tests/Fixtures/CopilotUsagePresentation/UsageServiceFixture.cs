#pragma warning disable GHCP001

using System.Collections.Concurrent;
using GitHub.Copilot.Rpc;
using Pagurian.Modules.Copilot;
using Pagurian.Sdk;

internal static class UsageServiceFixture
{
    private static int _checks;

    internal static async Task RunAsync(Logger log)
    {
        await ShortLivedRuntimeAndSchedule(log);
        await LoginAndCoalescing(log);
        await FailedStartup(log);
        await FailedStop(log);
        await SlowStop(log);
        await CancellationAndQueuedPublication(log);
        await ResponseStates(log);
        await CycleBoundary(log);
        Console.WriteLine($"Copilot Usage service lifecycle: PASS ({_checks} assertions).");
    }

    private static void Check(bool value, string message)
    {
        _checks++;
        if (!value) throw new InvalidOperationException(message);
    }

    private static async Task ShortLivedRuntimeAndSchedule(Logger log)
    {
        using var fixture = new Fixture(log);
        await fixture.Service.RequestRefreshAsync();
        Check(fixture.Used == 0 && fixture.Created.Count == 1 && fixture.Active == 0 &&
            fixture.Created[0].Disposed, "short-lived runtime stopped and disposed after initial refresh");
        fixture.UpstreamUsed = 2325;
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await fixture.Service.RequestRefreshAsync();
        Check(fixture.Used == 2325 && fixture.Created.Count == 2 && fixture.Active == 0 &&
            fixture.MaxActive == 1 && fixture.Created[1].Disposed,
            "each refresh reads live quota from a fresh short-lived runtime");
        Check(fixture.Service.State.Usage.PremiumInteractions!.PercentageText == "3%", "normalization");
        var samples = fixture.Store.Read(fixture.Account).Cycles.Single().Samples;
        Check(samples.Count == 2 && samples[0].Used == 0 && samples[1].Used == 2325,
            "every refresh sample is persisted chronologically");

        var china = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var octReset = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset Next(string at, TimeZoneInfo zone, DateTimeOffset? reset = null) =>
            CopilotUsageService.NextScheduledRefreshUtc(DateTimeOffset.Parse(at), zone, reset ?? octReset);

        // Regular HH:01 and HH:31 slots.
        Check(Next("2026-09-10T10:00:00+08:00", china) ==
            DateTimeOffset.Parse("2026-09-10T10:01:00+08:00"), "next HH:01");
        Check(Next("2026-09-10T10:01:00+08:00", china) ==
            DateTimeOffset.Parse("2026-09-10T10:31:00+08:00"), "HH:01 advances to HH:31");
        Check(Next("2026-09-10T10:31:00+08:00", china) ==
            DateTimeOffset.Parse("2026-09-10T11:01:00+08:00"), "HH:31 advances to next HH:01");
        // Local day wrap-up at 23:59, then 00:01 on the new day.
        Check(Next("2026-09-10T23:31:02+08:00", china) ==
            DateTimeOffset.Parse("2026-09-10T23:59:00+08:00"), "daily local 23:59 wrap-up");
        Check(Next("2026-09-10T23:59:02+08:00", china) ==
            DateTimeOffset.Parse("2026-09-11T00:01:00+08:00"), "post-midnight 00:01");
        // Non-reset day before 00:00 GMT skips 07:59 +08; cycle reset day hits 07:59 +08 (23:59 GMT).
        Check(Next("2026-09-15T07:31:02+08:00", china) ==
            DateTimeOffset.Parse("2026-09-15T08:01:00+08:00"),
            "non-reset day must not insert a 23:59 GMT poll");
        Check(Next("2026-10-01T07:31:02+08:00", china) ==
            DateTimeOffset.Parse("2026-10-01T07:59:00+08:00"),
            "cycle reset day must wrap up at ResetDate - 1 minute (23:59 GMT)");
        Check(Next("2026-10-01T07:59:02+08:00", china) ==
            DateTimeOffset.Parse("2026-10-01T08:01:00+08:00"),
            "after 23:59 GMT wrap-up, next slot is 00:01 GMT");
        // DST spring-forward skips invalid 02:xx local hour; fall-back hits both 01:xx hours.
        Check(Next("2026-03-08T01:31:00-05:00", eastern) ==
            DateTimeOffset.Parse("2026-03-08T03:01:00-04:00"), "DST spring-forward skips invalid hour");
        Check(Next("2026-11-01T01:31:00-04:00", eastern) ==
            DateTimeOffset.Parse("2026-11-01T01:01:00-05:00"), "DST fall-back polls repeated hour");
    }

    private static async Task LoginAndCoalescing(Logger log)
    {
        using var fixture = new Fixture(log);
        await fixture.Service.RequestRefreshAsync();
        var entered = Signal();
        var release = Signal();
        fixture.Configure = runtime =>
        {
            if (fixture.Created.Count == 2)
                runtime.BeforeQuota = async token =>
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                };
        };
        var refresh = fixture.Service.RequestRefreshAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(ReferenceEquals(refresh, fixture.Service.RequestRefreshAsync()), "refresh coalesced");
        fixture.UpstreamUsed = 300;
        var login = fixture.Service.RequestLoginAsync();
        Check(ReferenceEquals(login, fixture.Service.RequestLoginAsync()), "login coalesced");
        Check(ReferenceEquals(login, fixture.Service.RequestRefreshAsync()), "refresh joins pending login");
        release.TrySetResult();
        await Task.WhenAll(refresh, login);
        Check(fixture.Logins == 1 && fixture.Created.Count == 3 && fixture.Used == 300,
            "login serialized and read fresh state");
        Check(fixture.Active == 0 && fixture.MaxActive == 1 && !fixture.Service.State.IsLoggingIn,
            "login finishes cleanly with no lingering runtime");
    }

    private static async Task FailedStartup(Logger log)
    {
        using var fixture = new Fixture(log);
        fixture.Configure = runtime => runtime.BeforeStart =
            _ => Task.FromException(new IOException("fixture startup failure"));
        await fixture.Service.RequestRefreshAsync();
        Check(fixture.Service.State.Status == CopilotUsageStatus.Error, "startup error surfaced");
        Check(fixture.Created.Single().Disposed && fixture.Active == 0, "failed startup cleaned up");
        Check(!File.Exists(fixture.Store.PathFor(fixture.Account)), "startup failure creates no history");
        fixture.Configure = null;
        fixture.UpstreamUsed = 100;
        await fixture.Service.RequestRefreshAsync();
        var previous = fixture.Service.State;
        Check(previous.Status == CopilotUsageStatus.Ready && fixture.Created.Count == 2, "startup retry");
        fixture.Clock.Advance(TimeSpan.FromMinutes(30));
        fixture.Configure = runtime => runtime.BeforeStart =
            _ => Task.FromException(new IOException("fixture refresh failure"));
        await fixture.Service.RequestRefreshAsync();
        Check(fixture.Service.State.Status == CopilotUsageStatus.Error &&
            fixture.Service.State.Usage == previous.Usage &&
            fixture.Service.State.RefreshedAt == previous.RefreshedAt,
            "refresh failure retains old values without marking fresh");
        Check(fixture.Store.Read(fixture.Account).Cycles.Single().Samples.Single().Used == 100,
            "failure does not append a synthetic zero");
        fixture.Configure = null;
        fixture.UpstreamUsed = 200;
        await fixture.Service.RequestRefreshAsync();
        Check(fixture.Used == 200 && fixture.Active == 0 && fixture.MaxActive == 1, "refresh retry");
    }

    private static async Task FailedStop(Logger log)
    {
        using var fixture = new Fixture(log);
        fixture.Configure = runtime => runtime.BeforeStop =
            () => Task.FromException(new IOException("fixture graceful stop failure"));
        await fixture.Service.RequestRefreshAsync();
        var first = fixture.Created[0];
        Check(first.ForcedStops == 1 && first.Disposed && fixture.Active == 0,
            "graceful failure uses forced cleanup");

        Runtime? second = null;
        fixture.Configure = runtime =>
        {
            second = runtime;
            runtime.BeforeStop = () => Task.FromException(new IOException("fixture graceful stop failure"));
            runtime.BeforeForceStop = () => Task.FromException(new IOException("fixture forced stop failure"));
        };
        await fixture.Service.RequestRefreshAsync();
        Check(fixture.Service.State.Status == CopilotUsageStatus.Error &&
            fixture.Created.Count == 2 && second is { Active: true, Disposed: false },
            "failed cleanup retains lingering runtime for retry");
        fixture.Configure = null;
        second!.BeforeStop = null;
        second.BeforeForceStop = null;
        fixture.UpstreamUsed = 500;
        await fixture.Service.RequestRefreshAsync();
        Check(fixture.Used == 500 && second.Disposed && fixture.Active == 0 && fixture.MaxActive == 1,
            "cleanup retries lingering runtime before creating another");

        Runtime? third = null;
        fixture.Configure = runtime =>
        {
            third = runtime;
            runtime.BeforeStop = () => Task.FromException(new IOException("fixture graceful stop failure"));
            runtime.BeforeForceStop = () => Task.FromException(new IOException("fixture forced stop failure"));
        };
        await fixture.Service.RequestRefreshAsync();
        third!.BeforeForceStop = null;
        fixture.Service.Shutdown();
        Check(third.ForcedStops == 2 && third.Disposed && fixture.Active == 0, "shutdown forced cleanup");
    }

    private static async Task CancellationAndQueuedPublication(Logger log)
    {
        using (var fixture = new Fixture(log))
        {
            await fixture.Service.RequestRefreshAsync();
            var before = fixture.Service.State;
            var entered = Signal();
            fixture.Configure = runtime => runtime.BeforeStart = async token =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            };
            var refresh = fixture.Service.RequestRefreshAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Service.Shutdown();
            await refresh;
            Check(fixture.Active == 0 && fixture.Created.All(runtime => runtime.Disposed),
                "cancellation during startup cleans runtimes");
            Check(fixture.Service.State.RefreshedAt == before.RefreshedAt, "cancelled read never completes");
        }
        using (var fixture = new Fixture(log))
        {
            var entered = Signal();
            var release = Signal();
            Runtime? runtime = null;
            fixture.Configure = created =>
            {
                runtime = created;
                created.BeforeStop = () =>
                {
                    entered.TrySetResult();
                    return release.Task;
                };
                created.BeforeForceStop = () =>
                {
                    release.TrySetResult();
                    return Task.CompletedTask;
                };
            };
            var refresh = fixture.Service.RequestRefreshAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Service.Shutdown();
            await refresh;
            Check(runtime!.ForcedStops == 1 && fixture.Created.Count == 1 && fixture.Active == 0 &&
                fixture.Service.State.RefreshedAt is null,
                "cancellation during cleanup forces stop without publishing");
        }
        var queue = new ConcurrentQueue<Action>();
        using (var fixture = new Fixture(log, queue.Enqueue))
        {
            int changes = 0;
            fixture.Service.Changed += () => changes++;
            await fixture.Service.RequestRefreshAsync();
            fixture.Service.Shutdown();
            while (queue.TryDequeue(out var callback)) callback();
            Check(changes == 0 && fixture.Service.State.RefreshedAt is null,
                "queued publication fenced after shutdown");
            Check(fixture.Active == 0, "queued shutdown drains runtime");
            await fixture.Service.RequestRefreshAsync();
            Check(fixture.Created.Count == 1, "stopped service cannot create runtime");
        }
    }

    private static async Task SlowStop(Logger log)
    {
        using var fixture = new Fixture(log);
        var release = Signal();
        Runtime? runtime = null;
        fixture.Configure = created =>
        {
            runtime = created;
            created.BeforeStop = () => release.Task;
            created.BeforeForceStop = () =>
            {
                release.TrySetResult();
                return Task.CompletedTask;
            };
        };
        await fixture.Service.RequestRefreshAsync();
        Check(runtime!.ForcedStops == 1 && runtime.Disposed && fixture.Active == 0 &&
            fixture.MaxActive == 1, "hung graceful stop is bounded and forced");
    }

    private static async Task ResponseStates(Logger log)
    {
        using (var fixture = new Fixture(log))
        {
            fixture.Configure = runtime => runtime.Quota = null;
            await fixture.Service.RequestRefreshAsync();
            Check(fixture.Service.State.Status == CopilotUsageStatus.Ready &&
                fixture.Service.State.Usage.IsEmpty && fixture.Active == 0,
                "missing quota stays unavailable");
        }
        using (var fixture = new Fixture(log))
        {
            fixture.Configure = runtime => runtime.Authenticated = false;
            await fixture.Service.RequestRefreshAsync();
            Check(fixture.Service.State.Status == CopilotUsageStatus.Unauthenticated &&
                fixture.Created[0].QuotaReads == 0 && fixture.Active == 0,
                "unauthenticated does not read quota and stops runtime");
        }
        using (var fixture = new Fixture(log))
        {
            fixture.Reset = fixture.Clock.GetUtcNow().AddDays(-1);
            await fixture.Service.RequestRefreshAsync();
            Check(fixture.Used == 0 && fixture.Service.State.Usage.PremiumInteractions!.ResetIsEstimated &&
                fixture.Created.Count == 1, "zero and invalid reset normalize without extra boundary retry");
            var previous = fixture.Service.State;
            fixture.Configure = runtime => runtime.BeforeQuota =
                _ => Task.FromException(new IOException("fixture quota failure"));
            await fixture.Service.RequestRefreshAsync();
            Check(fixture.Service.State.Status == CopilotUsageStatus.Error &&
                fixture.Service.State.RefreshedAt == previous.RefreshedAt &&
                fixture.Active == 0, "quota error cleans runtime and is not fresh success");
        }
        using (var fixture = new Fixture(log))
        {
            fixture.UpstreamUsed = 100;
            fixture.Configure = runtime => runtime.Quota!["premium_interactions"].ResetDate =
                fixture.Clock.GetUtcNow().AddMilliseconds(500);
            await fixture.Service.RequestRefreshAsync();
            Check(fixture.Service.State.Usage.PremiumInteractions!.ResetIsEstimated &&
                fixture.Service.State.Usage.PremiumInteractions.ResetDate ==
                    new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
                "clock-skewed snapshot timestamp falls back to monthly reset");
            fixture.Clock.Advance(TimeSpan.FromMinutes(30));
            fixture.UpstreamUsed = 250;
            await fixture.Service.RequestRefreshAsync();
            var cycles = fixture.Store.Read(fixture.Account).Cycles;
            Check(cycles.Count == 1 &&
                cycles[0].Samples.Count == 2 &&
                cycles[0].Samples[0].Used == 100 &&
                cycles[0].Samples[1].Used == 250,
                "refreshes with skewed snapshot timestamps stay in one cycle");
        }
    }

    private static async Task CycleBoundary(Logger log)
    {
        using var fixture = new Fixture(log);
        fixture.Clock.ShiftUtc(fixture.Reset.AddSeconds(-1) - fixture.Clock.GetUtcNow());
        fixture.UpstreamUsed = 74000;
        fixture.Configure = runtime =>
        {
            if (fixture.Created.Count == 1)
                runtime.BeforeQuota = _ =>
                {
                    fixture.Clock.Advance(TimeSpan.FromSeconds(2));
                    fixture.UpstreamUsed = 75;
                    return Task.CompletedTask;
                };
        };
        await fixture.Service.RequestRefreshAsync();
        Check(fixture.Created.Count == 2 && fixture.Used == 75 && fixture.Active == 0 &&
            fixture.MaxActive == 1,
            "boundary retry reads from a new runtime, not pre-reset quota");
        Check(fixture.Service.State.Usage.PremiumInteractions!.ReadStartedAt >= fixture.Reset,
            "boundary retry records new read start");
        Check(fixture.Store.Read(fixture.Account).Cycles.Single().Samples.Single().Used == 75,
            "only current-cycle value recorded");
    }

    private static TaskCompletionSource Signal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Clock : TimeProvider
    {
        private long _elapsed;
        private long _utc = new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _elapsed);
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utc), TimeSpan.Zero);
        internal void Advance(TimeSpan duration)
        {
            Interlocked.Add(ref _elapsed, duration.Ticks);
            ShiftUtc(duration);
        }
        internal void ShiftUtc(TimeSpan duration) => Interlocked.Add(ref _utc, duration.Ticks);
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly Clock Clock = new();
        internal readonly CopilotUsageAccount Account = new("fixture", "https://github.com", "fake");
        internal readonly List<Runtime> Created = [];
        internal readonly CopilotUsageHistoryStore Store;
        internal readonly CopilotUsageService Service;
        internal long UpstreamUsed;
        internal DateTimeOffset Reset = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        internal Action<Runtime>? Configure;
        internal int Logins, Active, MaxActive;
        internal long? Used => Service.State.Usage.PremiumInteractions?.UsedRequests;
        private readonly string _directory = Path.Combine(Path.GetTempPath(),
            "pagurian-usage-runtime-" + Guid.NewGuid().ToString("N"));

        internal Fixture(Logger log, Action<Action>? dispatch = null)
        {
            Store = new(_directory);
            Service = new(Create, Clock, Store, dispatch ?? (action => action()), _ =>
            {
                Logins++;
                return Task.CompletedTask;
            });
            Service.Start(log, poll: false);
        }

        private ICopilotUsageRuntime Create()
        {
            var runtime = new Runtime(this)
            {
                Quota = new Dictionary<string, AccountQuotaSnapshot>
                {
                    ["premium_interactions"] = new()
                    {
                        EntitlementRequests = 75000,
                        UsedRequests = UpstreamUsed,
                        RemainingPercentage = 100 - UpstreamUsed * 100d / 75000,
                        ResetDate = Reset,
                    },
                },
            };
            Created.Add(runtime);
            Configure?.Invoke(runtime);
            return runtime;
        }

        public void Dispose()
        {
            Service.Shutdown();
            Check(Active == 0, "fixture leaked runtime");
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class Runtime(Fixture owner) : ICopilotUsageRuntime
    {
        internal IDictionary<string, AccountQuotaSnapshot>? Quota;
        internal bool Authenticated = true, Active, Disposed;
        internal int ForcedStops, QuotaReads;
        internal Func<CancellationToken, Task>? BeforeStart, BeforeQuota;
        internal Func<Task>? BeforeStop, BeforeForceStop;

        public async Task StartAsync(CancellationToken token)
        {
            Active = true;
            owner.Active++;
            owner.MaxActive = Math.Max(owner.MaxActive, owner.Active);
            if (BeforeStart is not null) await BeforeStart(token);
        }

        public Task<CopilotUsageAuthentication> GetAuthStatusAsync(CancellationToken token) =>
            Task.FromResult(new CopilotUsageAuthentication(Authenticated, owner.Account, null));

        public async Task<IDictionary<string, AccountQuotaSnapshot>?> GetQuotaAsync(CancellationToken token)
        {
            QuotaReads++;
            if (BeforeQuota is not null) await BeforeQuota(token);
            return Quota;
        }

        public async Task StopAsync()
        {
            if (BeforeStop is not null) await BeforeStop();
            Stop();
        }

        public async Task ForceStopAsync()
        {
            ForcedStops++;
            if (BeforeForceStop is not null) await BeforeForceStop();
            Stop();
        }

        private void Stop()
        {
            if (!Active) return;
            Active = false;
            owner.Active--;
        }

        public void Dispose()
        {
            Check(!Active, "live runtime disposed without stopping");
            Disposed = true;
        }
    }
}

#pragma warning restore GHCP001
