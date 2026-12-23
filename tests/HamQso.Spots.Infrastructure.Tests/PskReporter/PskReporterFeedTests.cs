using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Infrastructure.Protection;
using HamQso.Spots.Infrastructure.PskReporter;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Server;

namespace HamQso.Spots.Infrastructure.Tests.PskReporter;

/// <summary>The feed against a real MQTT broker in this process (no Docker, never the real PSKReporter).</summary>
public sealed class PskReporterFeedTests : IAsyncLifetime
{
    private readonly int port = FreePort();
    private readonly ConcurrentDictionary<string, bool> topics = new();
    private readonly ConcurrentQueue<string> clientIds = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Listener first = new();
    private readonly Listener second = new();
    private MqttServer broker = null!;
    private PskReporterFeed feed = null!;
    private Task running = Task.CompletedTask;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        broker = new MqttServerFactory().CreateMqttServer(new MqttServerOptionsBuilder()
            .WithDefaultEndpoint().WithDefaultEndpointBoundIPAddress(IPAddress.Loopback).WithDefaultEndpointBoundIPV6Address(IPAddress.None).WithDefaultEndpointPort(port).Build());
        broker.ClientConnectedAsync += e =>
        {
            clientIds.Enqueue(e.ClientId);
            return Task.CompletedTask;
        };
        broker.ClientSubscribedTopicAsync += e =>
        {
            topics[e.TopicFilter.Topic] = true;
            return Task.CompletedTask;
        };
        broker.ClientUnsubscribedTopicAsync += e =>
        {
            topics.TryRemove(e.TopicFilter, out _);
            return Task.CompletedTask;
        };
        await broker.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await running;
        if (feed is not null) await feed.DisposeAsync();
        if (broker.IsStarted) await broker.StopAsync();
        broker.Dispose();
        stop.Dispose();
    }

    private void Start(int cap = 5000)
    {
        var options = Options.Create(new ProtectionOptions { PskReporterHost = "127.0.0.1", PskReporterPort = port, PskReporterTls = false, PskReporterMaxCallsigns = cap });
        feed = new PskReporterFeed(options, [first, second], TimeProvider.System, NullLogger<PskReporterFeed>.Instance);
        running = feed.RunAsync(stop.Token);
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 250; i++)
        {
            if (condition()) return;
            await Task.Delay(20, Ct);
        }
        Assert.Fail($"not in 5 seconds: {what}");
    }

    private Task Publish(string sender, string payload) => broker.InjectApplicationMessage(
        new InjectedMqttApplicationMessage(new MqttApplicationMessageBuilder().WithTopic($"pskr/filter/v2/20m/FT8/{sender}/DL1ABC/JN56/JO40/248/230").WithPayload(payload).Build()) { SenderClientId = "test" }, Ct);

    private static string Json(string sender) => $$"""{"f":14074500,"md":"FT8","rp":-3,"t":1798000000,"sc":"{{sender}}","rc":"DL1ABC","rl":"JO40","b":"20m"}""";

    [Fact]
    public async Task It_listens_to_the_callsigns_wanted_with_their_suffixes_and_offers_each_report_to_everyone()
    {
        first.Wanted = ["IN3FOB"];
        second.Wanted = ["IU2DEMO"];
        Start();
        await Until(() => feed.StateOf("IU2DEMO").Status.State == RbnFeedState.Up, "up");

        Assert.Equal(PskTopics.For(["IN3FOB", "IU2DEMO"]).Order(), topics.Keys.Order());
        await Publish("K1ABC", Json("K1ABC"));
        await Publish("IU2DEMO.P", Json("IU2DEMO/P"));
        await Until(() => !second.Reports.IsEmpty, "a report");

        var report = Assert.Single(second.Reports);
        Assert.Equal(("IU2DEMO/P", DateTimeOffset.FromUnixTimeSeconds(1798000000)), (report.Sender, report.HeardAt!.Value));
        Assert.Equal(report, Assert.Single(first.Reports));
    }

    [Fact]
    public async Task A_callsign_opened_now_is_listened_to_at_once_and_one_no_longer_wanted_is_left()
    {
        first.Wanted = ["IN3FOB"];
        second.Wanted = ["K1ABC"];
        Start();
        await Until(() => topics.Count == 12 && feed.StateOf("K1ABC").Status.State == RbnFeedState.Up, "the first two callsigns");

        second.Wanted = ["IU2DEMO"];
        feed.Resync();

        // 5 seconds at most, less than the 10 of the regular round.
        await Until(() => PskTopics.For(["IN3FOB", "IU2DEMO"]).ToHashSet().SetEquals(topics.Keys), "the new callsign, without the old one");
    }

    [Fact]
    public async Task Stopping_while_a_subscription_waits_for_its_answer_is_a_clean_stop()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        broker.InterceptingSubscriptionAsync += _ =>
        {
            asked.TrySetResult();
            return answer.Task;
        };
        first.Wanted = ["IN3FOB"];
        Start();
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        await stop.CancelAsync();

        await running.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        answer.SetResult();
    }

    [Fact]
    public async Task Over_the_cap_the_first_listener_wins_and_a_callsign_left_out_is_down()
    {
        first.Wanted = ["IN3FOB"];
        second.Wanted = ["IU2DEMO"];
        Start(cap: 2);
        await Until(() => feed.StateOf("IU2DEMO").Status.State == RbnFeedState.Up, "up");
        var change = feed.StateOf("IU2DEMO/P").WaitForChangeAsync(Ct);

        first.Wanted = ["IN3FOB", "IN4FOB"];
        feed.Resync();

        await change.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(["IN3FOB", "IN4FOB"], feed.WantedCallsigns());
        Assert.Equal(3, feed.AskedCallsigns());
        Assert.Equal(RbnFeedState.Down, feed.StateOf("IU2DEMO/P").Status.State);
        Assert.Equal(RbnFeedState.Up, feed.StateOf("IN4FOB").Status.State);
        await Until(() => !topics.Keys.Any(t => t.Contains("IU2DEMO", StringComparison.Ordinal)), "unsubscribed");
    }

    [Fact]
    public async Task A_lost_connection_is_told_at_once_then_everything_is_subscribed_again_with_another_random_id()
    {
        second.Wanted = ["IU2DEMO"];
        Start();
        Assert.Equal(RbnFeedState.Down, feed.StateOf("IU2DEMO").Status.State);
        await Until(() => feed.StateOf("IU2DEMO").Status.State == RbnFeedState.Up, "up");
        var change = feed.StateOf("IU2DEMO").WaitForChangeAsync(Ct);

        topics.Clear();
        await broker.DisconnectClientAsync(clientIds.Single());

        await change.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(RbnFeedState.Reconnecting, feed.StateOf("IU2DEMO").Status.State);
        await Task.Delay(TimeSpan.FromSeconds(4), Ct);
        await Until(() => feed.StateOf("IU2DEMO").Status.State == RbnFeedState.Up, "up again");
        Assert.Equal(6, topics.Count);
        Assert.Equal(2, clientIds.Distinct().Count());
        Assert.All(clientIds, id => Assert.True(Guid.TryParseExact(id, "N", out _)));
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class Listener : IPskListener
    {
        public IReadOnlyList<string> Wanted { get; set; } = [];

        public ConcurrentQueue<PskReport> Reports { get; } = new();

        public IReadOnlyList<string> Callsigns() => Wanted;

        public void Offer(PskReport report, DateTimeOffset receivedAt) => Reports.Enqueue(report);
    }
}
