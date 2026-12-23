using System.Threading.Channels;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Callsigns;
using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Domain.PskReporter;

namespace HamQso.Spots.Application.PskReporter;

/// <summary>
/// An open stream of one callsign: who heard it in the last hour (<see cref="Snapshot"/>, in order of arrival, at
/// <see cref="At"/>) and, from that very moment, every new hearing (<see cref="Heard"/>). Dispose it at the end.
/// </summary>
public sealed class PskWatch(DateTimeOffset at, IReadOnlyList<PskHearing> snapshot, ChannelReader<PskHearing> heard, Action close) : IDisposable
{
    private int disposed;

    public DateTimeOffset At { get; } = at;

    public IReadOnlyList<PskHearing> Snapshot { get; } = snapshot;

    public ChannelReader<PskHearing> Heard { get; } = heard;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) close();
    }
}

/// <summary>
/// Who heard the callsigns open in the app (F346), in memory only: the last <see cref="Window"/> by the time of the
/// hearing, one row per station (its last hearing), <see cref="MaxStations"/> at most. A callsign is listened to
/// from its first stream until <see cref="Grace"/> after the last one, so who comes back finds the hour already
/// there. Callsigns are kept by their base: IU4VRB/P and IU4VRB are the same station.
/// </summary>
public sealed class PskHearings(TimeProvider time) : IPskListener
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(60);
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(60);
    public const int MaxStations = 200;

    /// <summary>Callsigns kept without a stream: opening and closing many cannot fill the memory, nor the feed's cap (5000).</summary>
    public const int MaxClosed = 2000;

    /// <summary>What a slow client can be behind; then the oldest hearings are lost to it.</summary>
    private const int MaxPending = 1000;

    private readonly Dictionary<string, Station> stations = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    /// <summary>Opens a stream of <paramref name="callsign"/>; nothing is lost or told twice between the snapshot and the hearings.</summary>
    public PskWatch Open(string callsign)
    {
        var key = Callsign.Base(callsign);
        var channel = Channel.CreateBounded<PskHearing>(new BoundedChannelOptions(MaxPending) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        lock (gate)
        {
            var now = time.GetUtcNow();
            Forget(now);
            if (!stations.TryGetValue(key, out var station)) stations[key] = station = new Station();
            station.Streams.Add(channel.Writer);
            return new PskWatch(now, station.Recent(now), channel.Reader, () => Close(station, channel.Writer));
        }
    }

    /// <summary>The callsigns with a stream first, then the closed ones, the last closed first.</summary>
    public IReadOnlyList<string> Callsigns()
    {
        lock (gate)
        {
            Forget(time.GetUtcNow());
            return [.. stations.OrderByDescending(s => s.Value.ClosedAt ?? DateTimeOffset.MaxValue).Select(s => s.Key)];
        }
    }

    public void Offer(PskReport report, DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(report);
        var key = Callsign.Base(report.Sender);
        lock (gate)
        {
            if (!stations.TryGetValue(key, out var station)) return;
            if (PskHearing.Of(report, receivedAt) is not { } hearing || !station.Add(hearing, receivedAt)) return;
            foreach (var stream in station.Streams) stream.TryWrite(hearing);
        }
    }

    private void Close(Station station, ChannelWriter<PskHearing> stream)
    {
        lock (gate)
        {
            station.Streams.Remove(stream);
            stream.TryComplete();
            if (station.Streams.Count == 0) station.ClosedAt = time.GetUtcNow();
        }
    }

    /// <summary>Drops the callsigns closed for longer than <see cref="Grace"/>, and the first closed over <see cref="MaxClosed"/>.</summary>
    private void Forget(DateTimeOffset now)
    {
        var closed = stations.Where(s => s.Value.ClosedAt is not null).OrderByDescending(s => s.Value.ClosedAt).ToList();
        foreach (var (key, _) in closed.Where((s, i) => i >= MaxClosed || now - s.Value.ClosedAt >= Grace)) stations.Remove(key);
    }

    /// <summary>One callsign: its open streams and who heard it, in order of arrival.</summary>
    private sealed class Station
    {
        private readonly List<PskHearing> hearings = [];

        public HashSet<ChannelWriter<PskHearing>> Streams { get; } = [];

        /// <summary>When its last stream ended; null while one is open.</summary>
        public DateTimeOffset? ClosedAt
        {
            get => Streams.Count > 0 ? null : field;
            set;
        }

        /// <summary>False when it is too old, or not newer than what the same station already heard.</summary>
        public bool Add(PskHearing hearing, DateTimeOffset now)
        {
            if (now - hearing.HeardAt > Window) return false;
            var known = hearings.FindIndex(h => h.Call == hearing.Call);
            if (known >= 0 && hearings[known].HeardAt >= hearing.HeardAt) return false;
            if (known >= 0) hearings.RemoveAt(known);
            hearings.Add(hearing);
            Trim(now);
            return true;
        }

        public IReadOnlyList<PskHearing> Recent(DateTimeOffset now)
        {
            Trim(now);
            return [.. hearings];
        }

        private void Trim(DateTimeOffset now)
        {
            hearings.RemoveAll(h => now - h.HeardAt > Window);
            if (hearings.Count > MaxStations) hearings.RemoveRange(0, hearings.Count - MaxStations);
        }
    }
}
