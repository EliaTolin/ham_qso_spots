using System.Diagnostics.CodeAnalysis;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Retry;
using Microsoft.Extensions.Logging;

namespace HamQso.Spots.Application.Ingestion;

/// <summary>
/// B533: the alerts waiting for Supabase. <see cref="IngestSpots"/> leaves them here and goes on; the worker sends
/// them with <see cref="SendDueAsync"/>, one call at a time. A group that fails (an error or a timeout) is tried again
/// while the others go on. Sending a group twice is safe: Supabase remembers the spots it alerted. The first wait is
/// there so that an attempt does not overlap the one before: a call given up after 10 s (B532) is sent again 70 s after
/// its start, and the function lasts longer than that only in very rare cases (1 call in 103,000, December 2026).
/// </summary>
[SuppressMessage("Naming", "CA1711", Justification = "It is the queue of the alerts.")]
public sealed partial class AlertQueue
{
    private static readonly RetryLimits Limits = new(MaxItems: 5000, RetryFrom: TimeSpan.FromMinutes(1), RetryUpTo: TimeSpan.FromMinutes(5))
    {
        GroupSize = IAlertNotifier.MaxSpotsPerCall,
        MaxAttempts = 5,
    };

    private readonly IAlertNotifier alerts;
    private readonly ILogger<AlertQueue> logger;
    private readonly RetryQueue<AlertSpot> queue;
    private readonly Lock padlock = new();

    public AlertQueue(IAlertNotifier alerts, TimeProvider time, ILogger<AlertQueue> logger)
    {
        this.alerts = alerts;
        this.logger = logger;
        queue = new RetryQueue<AlertSpot>(Limits, time, (a, now) => AlertableSpots.IsFresh(a.Spot, now), (count, reason) => LogDropped(logger, count, reason));
    }

    public void Offer(IReadOnlyList<AlertSpot> spots)
    {
        lock (padlock) queue.Add(spots);
    }

    /// <summary>Sends the new alerts and the failed groups whose wait is over. Not for concurrent calls.</summary>
    public async Task SendDueAsync(CancellationToken cancellationToken)
    {
        while (Take() is { } group)
        {
            try
            {
                await alerts.NotifyAsync(group.Items, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogFailed(logger, e, group.Items.Count, group.Attempts + 1);
                lock (padlock) queue.Failed(group);
            }
        }
    }

    private RetryGroup<AlertSpot>? Take()
    {
        lock (padlock) return queue.Take();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Alerts: a group of {Count} spots failed at attempt {Attempt}")]
    private static partial void LogFailed(ILogger logger, Exception exception, int count, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Alerts: {Count} spots given up: {Reason}")]
    private static partial void LogDropped(ILogger logger, int count, string reason);
}
