using System.Runtime.CompilerServices;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Rbn;

namespace HamQso.Spots.Application.Rbn;

/// <summary>
/// F183: the RBN as a source of the cluster. Reads the shared feed (the same
/// connection F71 keeps open), aggregates per station and frequency
/// (<see cref="RbnAggregate"/>: CQ in CW or RTTY, at least 2 skimmers) and gives
/// the episodes that changed every <see cref="DrainEvery"/>, timed on the lines'
/// arrival. From here a spot goes the way of every other source.
/// </summary>
public sealed class RbnClusterSource(IRbnFeed feed) : ISpotSource
{
    /// <summary>How often the aggregated spots come out: a skimmer joining shows within this.</summary>
    public static readonly TimeSpan DrainEvery = TimeSpan.FromSeconds(30);

    public string Name => RbnAggregate.Feed;

    public async IAsyncEnumerable<SpotBatch> ReadAsync(ISourceHealth health, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(health);
        var aggregate = new RbnAggregate();
        DateTimeOffset? lastDrain = null;
        DateTimeOffset last = default;
        await foreach (var line in feed.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            last = line.ReceivedAt;
            lastDrain ??= last;
            if (last - lastDrain >= DrainEvery)
            {
                lastDrain = last;
                if (Drain(aggregate, last, health) is { } batch) yield return batch;
            }
            aggregate.Add(line.Spot, line.ReceivedAt);
        }
        if (lastDrain is not null && Drain(aggregate, last, health) is { } rest) yield return rest;
    }

    private SpotBatch? Drain(RbnAggregate aggregate, DateTimeOffset now, ISourceHealth health)
    {
        health.Succeeded(Name);
        var spots = aggregate.Drain(now);
        return spots.Count == 0 ? null : new SpotBatch(Name, spots);
    }
}
