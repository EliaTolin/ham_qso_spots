using System.Net;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Limits;
using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Udp;

/// <summary>The ports with an account that can log (log_ports_active); null until first read: every port is tried.</summary>
internal sealed class PortDirectory
{
    private volatile IReadOnlySet<int>? active;

    public bool Loaded => active is not null;

    public int Count => active?.Count ?? 0;

    public bool IsActive(int port) => active?.Contains(port) ?? true;

    public void Set(IReadOnlySet<int> ports) => active = ports;
}

/// <summary>What happened to the packets, for /health and the logs.</summary>
internal sealed class PacketStats
{
    private long received, globalLimit, addressBlocked, portFlood, inactivePort, ignored, known, qsos, qsoLimit, dropped;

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
/// active, then the format (a known one makes the source trusted on the port, <see cref="IngestLimits.Trust"/>); each QSO within the port's QSO limits goes to the <see cref="QsoOutbox"/>. Nothing is ever
/// sent back: this class has no socket.
/// </summary>
internal sealed class PacketHandler(
    IngestLimits limits,
    PortDirectory directory,
    QsoOutbox outbox,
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
        if (!directory.IsActive(port)) return PacketOutcome.InactivePort;
        var decoded = Decode(port, packet);
        if (decoded?.Format is not { } format) return PacketOutcome.Ignored;
        limits.Trust(port, source);
        var now = time.GetUtcNow();
        seen.Packet(port, decoded.Program, now);
        foreach (var qso in decoded.Qsos)
        {
            if (!limits.TryQso(port))
            {
                stats.QsoLimit();
                seen.RefusedLimit(decoded.Program, format);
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
