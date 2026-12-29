using System.Net;
using HamQso.Spots.Application.Proxy;

namespace HamQso.UdpIngest.Limits;

/// <summary>What <see cref="IngestLimits.TryQso"/> says of one more QSO on a port.</summary>
internal enum QsoVerdict
{
    Accepted,
    /// <summary>The port already took <see cref="IngestOptions.PortQsosPerMinute"/> QSO this minute.</summary>
    MinuteLimit,
    /// <summary>The port already took <see cref="IngestOptions.PortQsosPerDay"/> QSO this UTC day (B437).</summary>
    DayLimit,
}

/// <summary>Why a packet is not read.</summary>
internal enum PacketVerdict
{
    Accepted,
    /// <summary>The whole server got more than <see cref="IngestOptions.GlobalPacketsPerSecond"/> this second.</summary>
    GlobalLimit,
    /// <summary>The address (IPv6: its /64) sent to too many ports and is ignored for a while.</summary>
    AddressBlocked,
    /// <summary>The port got more than <see cref="IngestOptions.PortPacketsPerMinute"/> this minute.</summary>
    PortFlood,
}

/// <summary>
/// F261, flood and abuse limits, in memory (a restart forgets them), O(1) for every packet:
/// <list type="bullet">
/// <item>the server: at most GlobalPacketsPerSecond packets a second, the rest dropped unread;</item>
/// <item>an address that sends to more than AddressMaxPorts ports in an hour (someone scanning the range) is
///   ignored for AddressBlock (IPv6 counted by /64, <see cref="AddressKey"/>);</item>
/// <item>a port: PortPacketsPerMinute packets a minute (WSJT-X sends a status a second and a heartbeat every 15 s);</item>
/// <item>QSO to log on a port: PortQsosPerMinute a minute and PortQsosPerDay a UTC day (<see cref="TryQso"/>);</item>
/// <item>a stray alert (a QSO on a port that is not active): one call an hour for each port and base callsign
///   (<see cref="TryStray"/>);</item>
/// <item>F314, the sample of a packet not recognized: <see cref="SamplesPerMinute"/> a minute per port
///   (<see cref="TrySample"/>).</item>
/// </list>
/// A source that sent a packet of a logging program to a port (<see cref="Trust"/>) is, on that port, for
/// TrustedFor: never blocked as a scanner, and counted apart with ten times the packets a minute. So a flood of
/// spoofed packets, or other users behind the same address (carrier-grade NAT), do not shut a working program out.
/// Fixed windows (the minute, the second, the UTC day): cheap, and good enough for limits this far above real use.
/// </summary>
internal sealed class IngestLimits(TimeProvider time, IngestOptions options)
{
    private static readonly TimeSpan AddressWindow = TimeSpan.FromHours(1);
    private static readonly TimeSpan TrustedFor = TimeSpan.FromHours(24);
    internal static readonly TimeSpan StrayEvery = TimeSpan.FromHours(1);
    private const int TrustedPacketsFactor = 10;

    /// <summary>F314: the samples of one port in a minute; enough to see what a program sends, not a flood of calls.</summary>
    internal const int SamplesPerMinute = 10;

    private readonly Lock gate = new();
    private readonly Dictionary<int, PortCounters> ports = [];
    private readonly Dictionary<string, AddressState> addresses = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Port, string Address), DateTimeOffset> trusted = [];
    private readonly Dictionary<(int Port, string BaseCallsign), DateTimeOffset> strays = [];
    private long globalSecond = -1;
    private int globalCount;
    private DateTimeOffset lastSweep = DateTimeOffset.MinValue;

    public int TrackedAddresses
    {
        get
        {
            lock (gate) return addresses.Count;
        }
    }

    public int TrustedSources
    {
        get
        {
            lock (gate) return trusted.Count;
        }
    }

    /// <summary>
    /// The source sent a packet of a logging program to the port: trusted there for TrustedFor, and the port no more
    /// counts for the address as a scanned one. Past MaxTrackedAddresses pairs, new ones are not trusted.
    /// </summary>
    public void Trust(int port, IPAddress? source)
    {
        var now = time.GetUtcNow();
        var key = AddressKey.Of(source);
        lock (gate)
        {
            if (trusted.Count >= options.MaxTrackedAddresses && !trusted.ContainsKey((port, key))) return;
            trusted[(port, key)] = now + TrustedFor;
            if (addresses.TryGetValue(key, out var state) && state.BlockedUntil is null) state.Ports.Remove(port);
        }
    }

    public PacketVerdict TryPacket(int port, IPAddress? source)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            var second = now.ToUnixTimeSeconds();
            if (second != globalSecond)
            {
                globalSecond = second;
                globalCount = 0;
            }
            if (++globalCount > options.GlobalPacketsPerSecond) return PacketVerdict.GlobalLimit;
            var key = AddressKey.Of(source);
            var isTrusted = trusted.TryGetValue((port, key), out var until) && until > now;
            Sweep(now);
            if (!isTrusted && !AddressAllows(key, port, now)) return PacketVerdict.AddressBlocked;
            var counters = Counters(port);
            var minute = now.ToUnixTimeSeconds() / 60;
            if (counters.PacketMinute != minute)
            {
                counters.PacketMinute = minute;
                counters.Packets = 0;
                counters.TrustedPackets = 0;
            }
            return isTrusted
                ? ++counters.TrustedPackets > options.PortPacketsPerMinute * TrustedPacketsFactor ? PacketVerdict.PortFlood : PacketVerdict.Accepted
                : ++counters.Packets > options.PortPacketsPerMinute ? PacketVerdict.PortFlood : PacketVerdict.Accepted;
        }
    }

    /// <summary>One more QSO to log on the port, or which limit refuses it (the day first; a refusal is not counted).</summary>
    public QsoVerdict TryQso(int port)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            var c = Counters(port);
            var minute = now.ToUnixTimeSeconds() / 60;
            var day = now.ToUnixTimeSeconds() / 86_400;
            if (c.QsoMinute != minute)
            {
                c.QsoMinute = minute;
                c.QsosThisMinute = 0;
            }
            if (c.QsoDay != day)
            {
                c.QsoDay = day;
                c.QsosToday = 0;
            }
            if (c.QsosToday >= options.PortQsosPerDay) return QsoVerdict.DayLimit;
            if (c.QsosThisMinute >= options.PortQsosPerMinute) return QsoVerdict.MinuteLimit;
            c.QsosThisMinute++;
            c.QsosToday++;
            return QsoVerdict.Accepted;
        }
    }

    /// <summary>F314: one more sample of a packet not recognized on the port (a refusal is not counted).</summary>
    public bool TrySample(int port)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            var c = Counters(port);
            var minute = now.ToUnixTimeSeconds() / 60;
            if (c.SampleMinute != minute)
            {
                c.SampleMinute = minute;
                c.Samples = 0;
            }
            if (c.Samples >= SamplesPerMinute) return false;
            c.Samples++;
            return true;
        }
    }

    /// <summary>
    /// The stray alert of <paramref name="baseCallsign"/> on <paramref name="port"/> can be sent: false when it was in
    /// the last <see cref="StrayEvery"/>, or when MaxTrackedAddresses pairs are already waiting their hour.
    /// </summary>
    public bool TryStray(int port, string baseCallsign)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            Sweep(now);
            if (strays.TryGetValue((port, baseCallsign), out var at) && at > now - StrayEvery) return false;
            if (strays.Count >= options.MaxTrackedAddresses && !strays.ContainsKey((port, baseCallsign))) return false;
            strays[(port, baseCallsign)] = now;
            return true;
        }
    }

    private PortCounters Counters(int port)
    {
        if (!ports.TryGetValue(port, out var c)) ports[port] = c = new PortCounters();
        return c;
    }

    /// <summary>
    /// The ports an address sent to in the last hour; past AddressMaxPorts it is blocked. With more than
    /// MaxTrackedAddresses addresses (a spoofed flood), new ones are not tracked: the port and global limits still hold.
    /// </summary>
    private bool AddressAllows(string key, int port, DateTimeOffset now)
    {
        if (!addresses.TryGetValue(key, out var state))
        {
            if (addresses.Count >= options.MaxTrackedAddresses) return true;
            addresses[key] = state = new AddressState();
        }
        state.LastSeen = now;
        if (state.BlockedUntil is { } until)
        {
            if (until > now) return false;
            state.BlockedUntil = null;
            state.Ports.Clear();
        }
        state.Ports[port] = now;
        foreach (var old in state.Ports.Where(p => p.Value <= now - AddressWindow).Select(p => p.Key).ToArray())
        {
            state.Ports.Remove(old);
        }
        if (state.Ports.Count <= options.AddressMaxPorts) return true;
        state.BlockedUntil = now + options.AddressBlock;
        state.Ports.Clear();
        return false;
    }

    /// <summary>Once a minute: forgets the addresses neither blocked nor seen in the last hour, the expired trust and stray hours.</summary>
    private void Sweep(DateTimeOffset now)
    {
        if (now - lastSweep < TimeSpan.FromMinutes(1)) return;
        lastSweep = now;
        foreach (var key in addresses
                     .Where(a => (a.Value.BlockedUntil is null || a.Value.BlockedUntil <= now) && a.Value.LastSeen <= now - AddressWindow)
                     .Select(a => a.Key).ToArray())
        {
            addresses.Remove(key);
        }
        foreach (var pair in trusted.Where(t => t.Value <= now).Select(t => t.Key).ToArray())
        {
            trusted.Remove(pair);
        }
        foreach (var pair in strays.Where(s => s.Value <= now - StrayEvery).Select(s => s.Key).ToArray())
        {
            strays.Remove(pair);
        }
    }

    private sealed class PortCounters
    {
        public long PacketMinute = -1;
        public int Packets;
        public int TrustedPackets;
        public long QsoMinute = -1;
        public int QsosThisMinute;
        public long QsoDay = -1;
        public int QsosToday;
        public long SampleMinute = -1;
        public int Samples;
    }

    private sealed class AddressState
    {
        public Dictionary<int, DateTimeOffset> Ports { get; } = [];
        public DateTimeOffset LastSeen { get; set; }
        public DateTimeOffset? BlockedUntil { get; set; }
    }
}
