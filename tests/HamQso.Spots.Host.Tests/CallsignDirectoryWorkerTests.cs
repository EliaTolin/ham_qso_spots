using System.Runtime.CompilerServices;
using HamQso.Spots.Application.CallsignDirectory;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.CallsignDirectory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Host.Tests;

/// <summary>F154: the registers are checked at start and every few hours; each run is logged, a failure never stops the worker.</summary>
public sealed class CallsignDirectoryWorkerTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 21, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task At_start_every_register_is_imported_and_each_outcome_is_logged()
    {
        var time = new FakeTimeProvider(Start);
        var store = new MemoryStore();
        var logs = new ListLogger();
        var refresh = new RefreshCallsignDirectory(
            [new Provider("fcc", 1, "K1ABC"), new Provider("ctu", 5, "OK1ABC"), new Provider("akos", 1) { Broken = true }],
            store, time);
        using var worker = new CallsignDirectoryWorker(refresh, time, logs);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => logs.Lines.Count == 3);
        await worker.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
        [
            "Information: Callsign directory: fcc imported, 1 callsigns, 0 gone from the register deleted",
            "Warning: Callsign directory: ctu read only 1 callsigns, previous import kept",
            "Error: Callsign directory: akos failed: HttpRequestException: down",
        ], logs.Lines);
    }

    [Fact]
    public async Task A_register_imported_this_week_is_not_read_again_at_the_next_check()
    {
        var time = new WaitingTime(Start);
        var store = new MemoryStore();
        var fcc = new Provider("fcc", 1, "K1ABC");
        using var worker = new CallsignDirectoryWorker(new RefreshCallsignDirectory([fcc], store, time), time, new ListLogger());

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => fcc.Reads == 1 && time.Timers == 1);
        time.Advance(CallsignDirectoryWorker.CheckEvery);
        await WaitFor(() => store.Runs == 2 && time.Timers == 2);
        Assert.Equal(1, fcc.Reads);

        time.Advance(RefreshCallsignDirectory.Every);
        await WaitFor(() => fcc.Reads == 2);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_store_that_cannot_be_read_is_logged_and_tried_again_later()
    {
        var time = new WaitingTime(Start);
        var store = new MemoryStore { DownOnce = true };
        var logs = new ListLogger();
        var fcc = new Provider("fcc", 1, "K1ABC");
        using var worker = new CallsignDirectoryWorker(new RefreshCallsignDirectory([fcc], store, time), time, logs);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => logs.Lines.Count == 1 && time.Timers == 1);
        Assert.Equal("Error: Callsign directory: refresh failed", logs.Lines[0]);

        time.Advance(CallsignDirectoryWorker.CheckEvery);
        await WaitFor(() => fcc.Reads == 1);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void With_the_directory_on_every_register_is_in_the_array_and_the_worker_runs()
    {
        using var host = new TestHost { Environment = "Production" };
        host.Settings["CallsignDirectory:Enabled"] = "true";

        var ids = host.Services.GetServices<ICallsignRegistryProvider>().Select(p => p.Id).ToList();

        Assert.Equal(["fcc", "mic", "anatel", "bnetza", "uke", "subtel", "traficom", "nkom", "ctu", "akos", "nmhh"], ids);
        Assert.NotNull(host.Services.GetService<RefreshCallsignDirectory>());
    }

    [Fact]
    public void In_a_local_run_the_directory_is_off()
    {
        using var host = new TestHost();

        Assert.Empty(host.Services.GetServices<ICallsignRegistryProvider>());
        Assert.Null(host.Services.GetService<RefreshCallsignDirectory>());
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    private sealed class Provider(string id, int minimum, params string[] calls) : ICallsignRegistryProvider
    {
        public string Id => id;

        public int MinimumEntries => minimum;

        public bool Broken { get; init; }

        public int Reads { get; private set; }

        public async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Reads++;
            await Task.Yield();
            if (Broken) throw new HttpRequestException("down");
            foreach (var c in calls) yield return new RegistryEntry(c);
        }
    }

    private sealed class MemoryStore : ICallsignDirectoryStore
    {
        private readonly Dictionary<string, DateTimeOffset> imports = [];

        public bool DownOnce { get; set; }

        public int Runs { get; private set; }

        public Task<IReadOnlyDictionary<string, DateTimeOffset>> LastImportsAsync(CancellationToken cancellationToken)
        {
            Runs++;
            if (DownOnce)
            {
                DownOnce = false;
                throw new InvalidOperationException("postgres down");
            }
            return Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(new Dictionary<string, DateTimeOffset>(imports));
        }

        public async Task<RegistryImport> ReplaceRegistryAsync(
            string registry, IAsyncEnumerable<RegistryEntry> entries, int minimum, DateTimeOffset at, CancellationToken cancellationToken)
        {
            var count = 0;
            await foreach (var _ in entries.WithCancellation(cancellationToken)) count++;
            if (count < minimum) return new RegistryImport(false, count, 0);
            imports[registry] = at;
            return new RegistryImport(true, count, 0);
        }

        public Task RecordFailureAsync(string registry, string reason, DateTimeOffset at, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Counts the waits started, so that a test moves the clock only once the worker is waiting.</summary>
    private sealed class WaitingTime(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private int timers;

        public int Timers => Volatile.Read(ref timers);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref timers);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    private sealed class ListLogger : ILogger<CallsignDirectoryWorker>
    {
        private readonly List<string> lines = [];

        public List<string> Lines
        {
            get
            {
                lock (lines) return [.. lines];
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (lines) lines.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }
}
