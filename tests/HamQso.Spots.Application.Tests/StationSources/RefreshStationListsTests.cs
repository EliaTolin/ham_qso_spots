using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.StationSources;
using HamQso.Spots.Domain.StationSources;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.StationSources;

/// <summary>F257: the LoTW and eQSL AG lists, once a day, only when they changed (ETag), never replaced by a short one.</summary>
public sealed class RefreshStationListsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 3, 40, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider time = new(Now);
    private readonly FakeStationStore store = new();
    private readonly FakeFeeds feeds = new();

    private RefreshStationLists Refresh() => new(store, feeds, time) { LotwMinimum = 1, EqslAgMinimum = 1 };

    private static readonly LotwUser K1abc = new("K1ABC", new DateTimeOffset(2026, 12, 7, 15, 21, 3, TimeSpan.Zero));

    [Fact]
    public async Task Lists_never_imported_are_downloaded_and_saved_with_their_ETag()
    {
        feeds.Lotw = _ => new ListDownload<LotwUser>([K1abc], "\"lotw-1\"");
        feeds.EqslAg = _ => new ListDownload<string>(["IU4VRB"], "\"eqsl-1\"");

        var results = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([StationListOutcome.Imported, StationListOutcome.Imported], results.Select(r => r.Outcome));
        Assert.Equal([K1abc], store.Lotw);
        Assert.Equal(["IU4VRB"], store.EqslAg);
        Assert.Equal("\"lotw-1\"", store.Runs[StationSourceIds.Lotw].ETag);
        Assert.Equal(Now, store.Runs[StationSourceIds.EqslAg].LastSuccessAt);
    }

    [Fact]
    public async Task A_304_with_the_saved_ETag_rewrites_nothing()
    {
        store.Runs[StationSourceIds.Lotw] = new StationSourceRun(StationSourceIds.Lotw, "\"lotw-1\"", Now.AddDays(-1), null, null, 238_800);
        store.Runs[StationSourceIds.EqslAg] = new StationSourceRun(StationSourceIds.EqslAg, null, Now, null, null, 5);

        var results = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(StationListOutcome.NotModified, results[0].Outcome);
        Assert.Equal(StationListOutcome.NotDue, results[1].Outcome);
        Assert.Equal(["\"lotw-1\""], feeds.LotwEtags);
        Assert.Empty(store.Lotw);
        Assert.Equal(Now, store.Runs[StationSourceIds.Lotw].LastSuccessAt);
        Assert.Equal(238_800, store.Runs[StationSourceIds.Lotw].Rows);
    }

    [Fact]
    public async Task A_list_already_imported_after_its_slot_is_not_downloaded_again()
    {
        store.Runs[StationSourceIds.Lotw] = new StationSourceRun(StationSourceIds.Lotw, null, Now.AddMinutes(-20), null, null, 1);
        store.Runs[StationSourceIds.EqslAg] = new StationSourceRun(StationSourceIds.EqslAg, null, Now.AddMinutes(-5), null, null, 1);

        var results = await Refresh().RunAsync(TestContext.Current.CancellationToken);

        Assert.All(results, r => Assert.Equal(StationListOutcome.NotDue, r.Outcome));
        Assert.Empty(feeds.LotwEtags);
    }

    [Fact]
    public async Task A_list_shorter_than_its_minimum_keeps_the_previous_import()
    {
        feeds.Lotw = _ => new ListDownload<LotwUser>([K1abc], null);
        feeds.EqslAg = _ => new ListDownload<string>(["IU4VRB"], null);

        var results = await new RefreshStationLists(store, feeds, time).RunAsync(TestContext.Current.CancellationToken);

        Assert.All(results, r => Assert.Equal(StationListOutcome.TooFew, r.Outcome));
        Assert.Empty(store.Lotw);
        Assert.Contains("fewer than", store.Runs[StationSourceIds.Lotw].LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_list_is_recorded_tried_again_after_an_hour_and_the_other_still_runs()
    {
        feeds.Lotw = _ => throw new HttpRequestException("503");
        feeds.EqslAg = _ => new ListDownload<string>(["IU4VRB"], null);
        var refresh = Refresh();

        var first = await refresh.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationListOutcome.Failed, first[0].Outcome);
        Assert.Equal(StationListOutcome.Imported, first[1].Outcome);
        Assert.Equal("HttpRequestException: 503", store.Runs[StationSourceIds.Lotw].LastError);

        time.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(StationListOutcome.NotDue, (await refresh.RunAsync(TestContext.Current.CancellationToken))[0].Outcome);
        time.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(StationListOutcome.Failed, (await refresh.RunAsync(TestContext.Current.CancellationToken))[0].Outcome);
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(StationListOutcome.Failed, (await refresh.RunAsync(TestContext.Current.CancellationToken))[0].Outcome);
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(StationListOutcome.NotDue, (await refresh.RunAsync(TestContext.Current.CancellationToken))[0].Outcome);
        Assert.Equal(3, feeds.LotwEtags.Count);
    }
}
