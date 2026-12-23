using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Callsigns;
using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Infrastructure.Feeds;
using HamQso.Spots.Infrastructure.Protection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace HamQso.Spots.Infrastructure.PskReporter;

/// <summary>
/// The PSKReporter live feed (MQTT, mqtt.pskreporter.info, run by M0LTE with the permission of the owner of
/// pskreporter.info: public, no account, no polling, no stated terms or limits). One connection for all the
/// users, narrow on purpose: it subscribes only to the topics of the callsigns its listeners want
/// (<see cref="PskTopics"/>, never the whole feed), up to Protection:PskReporterMaxCallsigns, the first listener's
/// first. The client id is random: nothing says who we are. Reconnects by itself.
/// </summary>
public sealed partial class PskReporterFeed(
    IOptions<ProtectionOptions> options,
    IEnumerable<IPskListener> listeners,
    TimeProvider time,
    ILogger<PskReporterFeed> logger) : IPskFeed, IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ResyncEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(2);
    /// <summary>A connection up this long was a good one: the next wait is the shortest again.</summary>
    private static readonly TimeSpan StableAfter = TimeSpan.FromMinutes(1);
    private const int SubscribeChunk = 100;

    private readonly IMqttClient client = new MqttClientFactory().CreateMqttClient();
    private readonly IPskListener[] listenerList = [.. listeners];
    private readonly FeedStateTracker state = new(time);
    private readonly HashSet<string> subscribed = new(StringComparer.Ordinal);
    private TaskCompletionSource resync = NewSignal();
    private volatile HashSet<string> leftOut = new(StringComparer.Ordinal);

    public bool IsConnected => client.IsConnected;

    /// <summary>Why the feed was last lost; null when connected or never tried.</summary>
    public string? LastError { get; private set; }

    public string Host => options.Value.PskReporterHost;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        client.ApplicationMessageReceivedAsync += OnMessage;
        client.DisconnectedAsync += OnDisconnected;
        var backoff = MinBackoff;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                long? up = null;
                try
                {
                    await ConnectAsync(cancellationToken).ConfigureAwait(false);
                    LastError = null;
                    up = time.GetTimestamp();
                    await StayAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                {
                    LastError = e.Message;
                    LogDropped(logger, Host, e.Message);
                }
                state.Dropped();
                subscribed.Clear();
                if (up is { } since && time.GetElapsedTime(since) >= StableAfter) backoff = MinBackoff;
                await Task.Delay(backoff, time, cancellationToken).ConfigureAwait(false);
                backoff = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, backoff.Ticks * 2));
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping: MQTTnet gives a request cut short as a timeout, not always as a cancellation.
        }
        finally
        {
            client.ApplicationMessageReceivedAsync -= OnMessage;
            client.DisconnectedAsync -= OnDisconnected;
        }
    }

    /// <summary>One message of the feed: read once, offered to every listener.</summary>
    public void Handle(ReadOnlySpan<byte> payload)
    {
        if (PskReportParser.Parse(payload) is not { } report) return;
        var now = time.GetUtcNow();
        foreach (var listener in listenerList) listener.Offer(report, now);
    }

    public IFeedState StateOf(string callsign) => new CallsignState(this, Callsign.Base(callsign));

    public void Resync() => Volatile.Read(ref resync).TrySetResult();

    /// <summary>The callsigns subscribed: the listeners' in their order, up to the cap.</summary>
    public IReadOnlyList<string> WantedCallsigns() => Split().Wanted;

    private (IReadOnlyList<string> Wanted, HashSet<string> LeftOut) Split()
    {
        var all = listenerList.SelectMany(l => l.Callsigns()).Distinct(StringComparer.Ordinal).ToList();
        var cap = options.Value.PskReporterMaxCallsigns;
        return ([.. all.Take(cap)], all.Skip(cap).ToHashSet(StringComparer.Ordinal));
    }

    private Task OnMessage(MqttApplicationMessageReceivedEventArgs e)
    {
        Handle(System.Buffers.BuffersExtensions.ToArray(e.ApplicationMessage.Payload));
        return Task.CompletedTask;
    }

    private Task OnDisconnected(MqttClientDisconnectedEventArgs e)
    {
        state.Dropped();
        Resync();
        return Task.CompletedTask;
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(o.PskReporterHost, o.PskReporterPort)
            .WithClientId(Guid.NewGuid().ToString("N"))
            .WithCleanSession()
            .WithTimeout(ConnectTimeout);
        if (o.PskReporterTls) builder = builder.WithTlsOptions(t => t.UseTls());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);
        await client.ConnectAsync(builder.Build(), timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Follows the callsigns wanted while connected: at once after <see cref="Resync"/>, and every <see cref="ResyncEvery"/>.</summary>
    private async Task StayAsync(CancellationToken cancellationToken)
    {
        while (client.IsConnected)
        {
            // Renewed before looking, so a change made while subscribing is not missed.
            var wake = NewSignal();
            Volatile.Write(ref resync, wake);
            await SyncAsync(cancellationToken).ConfigureAwait(false);
            if (!client.IsConnected) break;
            state.Set(RbnFeedState.Up);
            await Task.WhenAny(wake.Task, Task.Delay(ResyncEvery, time, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        throw new InvalidOperationException("connection to the PSKReporter feed lost");
    }

    private async Task SyncAsync(CancellationToken cancellationToken)
    {
        var (callsigns, over) = Split();
        if (!over.SetEquals(leftOut))
        {
            // Once when it starts, not at every change: the protected callsigns come first and are the last to be left out.
            if (leftOut.Count == 0) LogLeftOut(logger, over.Count, options.Value.PskReporterMaxCallsigns);
            leftOut = over;
            state.Wake();
        }
        var wanted = PskTopics.For(callsigns).ToHashSet(StringComparer.Ordinal);
        foreach (var chunk in subscribed.Except(wanted).Chunk(SubscribeChunk))
        {
            var unsub = new MqttClientUnsubscribeOptionsBuilder();
            foreach (var t in chunk) unsub.WithTopicFilter(t);
            await client.UnsubscribeAsync(unsub.Build(), cancellationToken).ConfigureAwait(false);
            subscribed.ExceptWith(chunk);
        }
        foreach (var chunk in wanted.Except(subscribed).Chunk(SubscribeChunk))
        {
            var sub = new MqttClientSubscribeOptionsBuilder();
            foreach (var t in chunk) sub.WithTopicFilter(t, MqttQualityOfServiceLevel.AtMostOnce);
            await client.SubscribeAsync(sub.Build(), cancellationToken).ConfigureAwait(false);
            subscribed.UnionWith(chunk);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (client.IsConnected) await client.DisconnectAsync().ConfigureAwait(false);
        client.Dispose();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PSKReporter feed {Host} not available, retrying: {Reason}")]
    private static partial void LogDropped(ILogger logger, string host, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PSKReporter feed: {Count} callsigns over the cap of {Cap} are not listened to")]
    private static partial void LogLeftOut(ILogger logger, int count, int cap);

    /// <summary>The state for one callsign: the connection's, or down when the cap leaves the callsign out.</summary>
    private sealed class CallsignState(PskReporterFeed feed, string callsign) : IFeedState
    {
        public RbnFeedStatus Status => feed.leftOut.Contains(callsign) ? new RbnFeedStatus(RbnFeedState.Down, null) : feed.state.Status;

        public Task WaitForChangeAsync(CancellationToken cancellationToken) => feed.state.WaitForChangeAsync(cancellationToken);
    }
}
