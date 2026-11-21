using System.Runtime.CompilerServices;
using HamQso.Spots.Application.CallsignDirectory;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.CallsignDirectory;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.CallsignDirectory;

/// <summary>F154: the array of registers, each imported once a week, one failing never stopping the others.</summary>
public sealed class RefreshCallsignDirectoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 3, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider time = new(Now);
    private readonly FakeStore store = new();

    private RefreshCallsignDirectory Refresh(params ICallsignRegistryProvider[] providers) => new(providers, store, time);

    [Fact]
    public async Task Every_register_never_imported_is_read_and_its_normalized_rows_saved()
    {
        var fcc = new FakeProvider("fcc", new RegistryEntry("w6/k1abc/p") { City = " Boston " }, new RegistryEntry("not a call"));
        var mic = new FakeProvider("mic", new RegistryEntry("JA1ABC"));

        var results = await Refresh(fcc, mic).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([RegistryRefreshOutcome.Imported, RegistryRefreshOutcome.Imported], results.Select(r => r.Outcome));
        var k1abc = Assert.Single(store.Saved["fcc"]);
        Assert.Equal(("K1ABC", "Boston", 291), (k1abc.Callsign, k1abc.City, k1abc.Dxcc));
        Assert.Equal("JA1ABC", Assert.Single(store.Saved["mic"]).Callsign);
        Assert.Equal(Now, store.SavedAt["fcc"]);
    }

    [Fact]
    public async Task A_licence_expired_before_today_is_not_saved()
    {
        var fcc = new FakeProvider("fcc",
            new RegistryEntry("K1ABC") { ExpiresOn = new DateOnly(2026, 11, 20) },
            new RegistryEntry("K1ABD") { ExpiresOn = new DateOnly(2026, 11, 21) });

        await Refresh(fcc).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("K1ABD", Assert.Single(store.Saved["fcc"]).Callsign);
    }

    [Fact]
    public async Task A_register_imported_less_than_a_week_ago_is_not_read_again()
    {
        store.LastImports["fcc"] = Now - TimeSpan.FromDays(6.9);
        store.LastImports["mic"] = Now - TimeSpan.FromDays(7);
        var fcc = new FakeProvider("fcc", new RegistryEntry("K1ABC"));
        var mic = new FakeProvider("mic", new RegistryEntry("JA1ABC"));

        var results = await Refresh(fcc, mic).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([RegistryRefreshOutcome.NotDue, RegistryRefreshOutcome.Imported], results.Select(r => r.Outcome));
        Assert.Equal(0, fcc.Reads);
        Assert.Equal(1, mic.Reads);
    }

    [Fact]
    public async Task A_register_that_fails_is_recorded_and_the_next_ones_still_run()
    {
        var broken = new FakeProvider("bnetza") { Failure = new HttpRequestException("503 Service Unavailable") };
        var mic = new FakeProvider("mic", new RegistryEntry("JA1ABC"));

        var results = await Refresh(broken, mic).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(RegistryRefreshOutcome.Failed, results[0].Outcome);
        Assert.Equal("HttpRequestException: 503 Service Unavailable", results[0].Error);
        Assert.Equal(("bnetza", "HttpRequestException: 503 Service Unavailable"), Assert.Single(store.Failures));
        Assert.Equal(RegistryRefreshOutcome.Imported, results[1].Outcome);
    }

    [Fact]
    public async Task Fewer_callsigns_than_the_minimum_keep_the_previous_import()
    {
        var fcc = new FakeProvider("fcc", new RegistryEntry("K1ABC")) { Minimum = 2 };

        var result = Assert.Single(await Refresh(fcc).RunAsync(TestContext.Current.CancellationToken));

        Assert.Equal((RegistryRefreshOutcome.TooFew, 1), (result.Outcome, result.Callsigns));
    }

    [Fact]
    public async Task A_register_that_never_ends_is_stopped_and_the_next_ones_still_run()
    {
        var stalled = new FakeProvider("bnetza") { Stall = true };
        var mic = new FakeProvider("mic", new RegistryEntry("JA1ABC"));
        var refresh = new RefreshCallsignDirectory([stalled, mic], store, time) { MaxDuration = TimeSpan.FromMilliseconds(50) };

        var results = await refresh.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal((RegistryRefreshOutcome.Failed, "stopped after 00:00:00.0500000"), (results[0].Outcome, results[0].Error));
        Assert.Equal(RegistryRefreshOutcome.Imported, results[1].Outcome);
    }

    [Fact]
    public async Task A_failure_that_cannot_be_recorded_does_not_stop_the_run()
    {
        store.FailuresBroken = true;
        var broken = new FakeProvider("bnetza") { Failure = new HttpRequestException("503") };
        var mic = new FakeProvider("mic", new RegistryEntry("JA1ABC"));

        var results = await Refresh(broken, mic).RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(("HttpRequestException: 503", RegistryRefreshOutcome.Imported), (results[0].Error, results[1].Outcome));
    }

    [Fact]
    public async Task Stopping_the_server_stops_the_run_without_recording_a_failure()
    {
        using var stop = new CancellationTokenSource();
        var fcc = new FakeProvider("fcc", new RegistryEntry("K1ABC")) { OnRead = stop.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Refresh(fcc).RunAsync(stop.Token));
        Assert.Empty(store.Failures);
    }

    private sealed class FakeProvider(string id, params RegistryEntry[] entries) : ICallsignRegistryProvider
    {
        public string Id => id;

        public int Minimum { get; init; } = 1;

        public int MinimumEntries => Minimum;

        public Exception? Failure { get; init; }

        public Action? OnRead { get; init; }

        public bool Stall { get; init; }

        public int Reads { get; private set; }

        public async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Reads++;
            OnRead?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            if (Stall) await Task.Delay(Timeout.Infinite, cancellationToken);
            foreach (var e in entries)
            {
                await Task.Yield();
                yield return e;
            }
        }
    }

    private sealed class FakeStore : ICallsignDirectoryStore
    {
        public Dictionary<string, DateTimeOffset> LastImports { get; } = [];

        public Dictionary<string, List<RegistryEntry>> Saved { get; } = [];

        public Dictionary<string, DateTimeOffset> SavedAt { get; } = [];

        public List<(string Registry, string Reason)> Failures { get; } = [];

        public bool FailuresBroken { get; set; }

        public Task<IReadOnlyDictionary<string, DateTimeOffset>> LastImportsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(LastImports);

        public async Task<RegistryImport> ReplaceRegistryAsync(
            string registry, IAsyncEnumerable<RegistryEntry> entries, int minimum, DateTimeOffset at, CancellationToken cancellationToken)
        {
            var rows = new List<RegistryEntry>();
            await foreach (var e in entries.WithCancellation(cancellationToken)) rows.Add(e);
            if (rows.Count < minimum) return new RegistryImport(false, rows.Count, 0);
            Saved[registry] = rows;
            SavedAt[registry] = at;
            return new RegistryImport(true, rows.Count, 0);
        }

        public Task RecordFailureAsync(string registry, string reason, DateTimeOffset at, CancellationToken cancellationToken)
        {
            if (FailuresBroken) throw new InvalidOperationException("postgres down");
            Failures.Add((registry, reason));
            return Task.CompletedTask;
        }
    }
}
