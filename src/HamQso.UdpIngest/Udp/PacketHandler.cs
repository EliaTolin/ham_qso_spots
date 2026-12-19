using System.Net;
using HamQso.Spots.Domain.Callsigns;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Limits;
using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Udp;

/// <summary>
/// The ports with an account that can log (log_ports_active); null until first read: every port is tried, none is
/// sampled.
/// </summary>
internal sealed class PortDirectory
{
    private volatile ActivePorts? active;

    public bool Loaded => active is not null;

    public int Count => active?.Ports.Count ?? 0;

    public bool IsActive(int port) => active?.Ports.Contains(port) ?? true;

    /// <summary>F314: the owner of the port has the diagnostics on (the backend checks it again for every sample).</summary>
    public bool IsDiagnosed(int port) => active?.Diagnosed.Contains(port) ?? false;

    public void Set(ActivePorts ports) => active = ports;

    public void Set(IReadOnlySet<int> ports) => Set(new ActivePorts(ports, new HashSet<int>()));
}

/// <summary>What happened to the packets, for /health and the logs.</summary>
internal sealed class PacketStats
{
    private long received, globalLimit, addressBlocked, portFlood, inactivePort, ignored, known, qsos, qsoLimit, dropped, strays;

    public long Received => Interlocked.Read(ref received);

    public void Count(PacketOutcome outcome)
    {
        switch (outcome)
        {
            case PacketOutcome.GlobalLimit: Interlocked.Increment(ref globalLimit); break;
            case PacketOutcome.AddressBlocked: Interlocked.Increment(ref addressBlocked); break;
            case PacketOutcome.PortFlood: Interlocked.Increment(ref portFlood); break;
            case PacketOutcome.InactivePort: Interlocked.Increment(ref inactivePort); break;
            case PacketOutcome.Ignored: Interlocked.Increment(ref ignored); break;
            case PacketOutcome.Known: Interlocked.Increment(ref known); break;
        }
        Interlocked.Increment(ref received);
    }

    public void Qso() => Interlocked.Increment(ref qsos);

    public void QsoLimit() => Interlocked.Increment(ref qsoLimit);

    public void Dropped() => Interlocked.Increment(ref dropped);

    public void Stray() => Interlocked.Increment(ref strays);

    public Dictionary<string, long> Snapshot() => new(StringComparer.Ordinal)
    {
        ["received"] = Received,
        ["global_limit"] = Interlocked.Read(ref globalLimit),
        ["address_blocked"] = Interlocked.Read(ref addressBlocked),
        ["port_flood"] = Interlocked.Read(ref portFlood),
        ["inactive_port"] = Interlocked.Read(ref inactivePort),
        ["ignored"] = Interlocked.Read(ref ignored),
        ["known"] = Interlocked.Read(ref known),
        ["qsos"] = Interlocked.Read(ref qsos),
        ["qso_limit"] = Interlocked.Read(ref qsoLimit),
        ["dropped"] = Interlocked.Read(ref dropped),
        ["strays"] = Interlocked.Read(ref strays),
    };
}

internal enum PacketOutcome
{
    GlobalLimit,
    AddressBlocked,
    PortFlood,
    InactivePort,
    Ignored,
    Known,
}

/// <summary>
/// F261: one UDP packet that arrived on a personal port. Limits first (unread when over), then the port must be
/// active, then the format (a known one makes the source trusted on the port, <see cref="IngestLimits.Trust"/>); each QSO within the port's QSO limits goes to the <see cref="QsoOutbox"/>. A QSO on a port
/// that is not active is never logged: only its station callsign is read, for the "old or wrong port" alert
/// (<see cref="Stray"/>). A packet not recognized on a port whose owner has the diagnostics on is sampled
/// (<see cref="Sample"/>). Nothing is ever sent back: this class has no socket.
/// </summary>
internal sealed class PacketHandler(
    IngestLimits limits,
    PortDirectory directory,
    QsoOutbox outbox,
    StraySender strays,
    SampleSender samples,
    SeenTracker seen,
    PacketStats stats,
    ErrorReporter errors,
    TimeProvider time)
{
    public PacketOutcome Handle(int port, IPAddress? source, ReadOnlySpan<byte> packet)
    {
        var outcome = Read(port, source, packet);
        stats.Count(outcome);
        return outcome;
    }

    private PacketOutcome Read(int port, IPAddress? source, ReadOnlySpan<byte> packet)
    {
        switch (limits.TryPacket(port, source))
        {
            case PacketVerdict.GlobalLimit: return PacketOutcome.GlobalLimit;
            case PacketVerdict.AddressBlocked: return PacketOutcome.AddressBlocked;
            case PacketVerdict.PortFlood: return PacketOutcome.PortFlood;
        }
        var decoded = Decode(port, packet);
        if (!directory.IsActive(port))
        {
            Stray(port, decoded);
            return PacketOutcome.InactivePort;
        }
        if (decoded?.Format is not { } format)
        {
            Sample(port, decoded, packet);
            return PacketOutcome.Ignored;
        }
        limits.Trust(port, source);
        var now = time.GetUtcNow();
        seen.Packet(port, decoded.Program, now);
        foreach (var qso in decoded.Qsos)
        {
            var verdict = limits.TryQso(port);
            if (verdict != QsoVerdict.Accepted)
            {
                stats.QsoLimit();
                seen.RefusedLimit(port, decoded.Program, format, verdict);
                continue;
            }
            if (!outbox.TryAdd(new PendingQso(port, decoded.Program, format, qso, now)))
            {
                stats.Dropped();
                seen.Dropped(decoded.Program, format);
                errors.Report("log_ingest_outbox_full", "OutboxFull", "QSO dropped: too many waiting for the backend",
                    "PacketHandler.Read", new System.Text.Json.Nodes.JsonObject { ["waiting"] = outbox.Count });
                continue;
            }
            stats.Qso();
        }
        return PacketOutcome.Known;
    }

    /// <summary>
    /// A packet of a known format on a port that is not active: its first QSO with a station callsign (heartbeats and
    /// status have none) goes to log_ingest_stray, once an hour for the port and the base callsign. The source is
    /// not trusted: the scanner limits already held.
    /// </summary>
    private void Stray(int port, DecodedPacket? decoded)
    {
        if (decoded?.Format is not { } format) return;
        var station = decoded.Qsos.Select(q => (string?)q["station_callsign"]).FirstOrDefault(Callsign.IsPlausible);
        if (station is null || !limits.TryStray(port, Callsign.Base(station))) return;
        stats.Stray();
        strays.Add(new StrayQso(port, decoded.Program, format, station.Trim().ToUpperInvariant()));
    }

    /// <summary>
    /// F314: the first characters of a packet not recognized go to the diagnostic log of the owner of the port, only
    /// while its diagnostics is on, at most <see cref="IngestLimits.SamplesPerMinute"/> a minute for the port.
    /// </summary>
    private void Sample(int port, DecodedPacket? decoded, ReadOnlySpan<byte> packet)
    {
        if (!directory.IsDiagnosed(port) || !limits.TrySample(port)) return;
        samples.Add(PacketSample.Of(port, decoded?.Ignored, packet));
    }

    /// <summary>A packet the reader cannot handle is ignored and reported: it never stops the port.</summary>
    private DecodedPacket? Decode(int port, ReadOnlySpan<byte> packet)
    {
        try
        {
            return PacketDecoder.Decode(packet);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or InvalidOperationException or IndexOutOfRangeException)
        {
            errors.Report("log_ingest_decode", e.GetType().Name, e.Message, "PacketHandler.Decode",
                new System.Text.Json.Nodes.JsonObject { ["port"] = port }, e);
            return null;
        }
    }
}
