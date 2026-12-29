using System.Text.Json.Nodes;
using HamQso.UdpIngest.Limits;

namespace HamQso.UdpIngest.Ingest;

/// <summary>
/// What log_ports_seen receives once a minute: per port, the last packet of a known format (the app shows "program
/// connected") and the QSO refused by the limit of the minute (refused_limit, the app shows "too many QSO in a
/// minute") or of the UTC day (refused_daily_limit, B437); by program and format, the QSO that never reached
/// log_ingest_qso (over the limits, or dropped) and the stray alerts that could not be sent. Kept and sent again when
/// the backend does not answer.
/// </summary>
internal sealed class SeenTracker
{
    private readonly Lock gate = new();
    private readonly Dictionary<int, PortSeen> ports = [];
    private readonly Dictionary<(string Program, string Format), Counters> counters = [];

    public void Packet(int port, string program, DateTimeOffset at)
    {
        lock (gate)
        {
            var p = ports.GetValueOrDefault(port);
            ports[port] = p with { At = at, Program = program };
        }
    }

    /// <summary>A QSO of <paramref name="port"/> refused by the limit of the minute or of the day (<paramref name="limit"/>).</summary>
    public void RefusedLimit(int port, string program, string format, QsoVerdict limit)
    {
        var refused = limit == QsoVerdict.DayLimit ? new Refusals(0, 1) : new Refusals(1, 0);
        lock (gate)
        {
            var p = ports.GetValueOrDefault(port);
            ports[port] = p with { Program = p.Program ?? program, Refused = p.Refused + refused };
            Add(program, format, new Counters(refused, 0, 0));
        }
    }

    public void Dropped(string program, string format)
    {
        lock (gate) Add(program, format, new Counters(default, 1, 0));
    }

    /// <summary>A stray alert (log_ingest_stray) that could not be sent: counted, never retried.</summary>
    public void StrayFailed(string program, string format)
    {
        lock (gate) Add(program, format, new Counters(default, 0, 1));
    }

    private void Add((string Program, string Format) key, Counters more) =>
        counters[key] = counters.GetValueOrDefault(key) + more;

    private void Add(string program, string format, Counters more) => Add((program, format), more);

    /// <summary>Sends what was seen since the last time; on failure it is merged back for the next one.</summary>
    public async Task FlushAsync(IIngestApi api, CancellationToken cancellationToken)
    {
        KeyValuePair<int, PortSeen>[] seenPorts;
        KeyValuePair<(string Program, string Format), Counters>[] seenCounters;
        lock (gate)
        {
            seenPorts = [.. ports];
            seenCounters = [.. counters];
            ports.Clear();
            counters.Clear();
        }
        if (seenPorts.Length == 0 && seenCounters.Length == 0) return;
        var body = new JsonObject
        {
            ["ports"] = new JsonArray([.. seenPorts.Select(p => (JsonNode)Port(p.Key, p.Value))]),
            ["counters"] = new JsonArray([.. seenCounters.Select(c => (JsonNode)new JsonObject
            {
                ["program"] = c.Key.Program, ["format"] = c.Key.Format,
                ["refused_limit"] = c.Value.Refused.Minute, ["refused_daily_limit"] = c.Value.Refused.Day,
                ["dropped"] = c.Value.Dropped, ["stray_failed"] = c.Value.StrayFailed,
            })]),
        };
        try
        {
            await api.SeenAsync(body, cancellationToken).ConfigureAwait(false);
        }
        catch (BackendUnavailableException)
        {
            lock (gate)
            {
                foreach (var (port, value) in seenPorts)
                {
                    ports[port] = ports.TryGetValue(port, out var newer) ? newer.After(value) : value;
                }
                foreach (var (key, value) in seenCounters) Add(key, value);
            }
            throw;
        }
    }

    private static JsonObject Port(int port, PortSeen seen)
    {
        var o = new JsonObject { ["port"] = port };
        if (seen.At is { } at) o["at"] = at.ToString("O");
        if (seen.Program is { } program) o["program"] = program;
        if (seen.Refused.Minute > 0) o["refused_limit"] = seen.Refused.Minute;
        if (seen.Refused.Day > 0) o["refused_daily_limit"] = seen.Refused.Day;
        return o;
    }

    /// <summary>A port since the last send: its last packet (none when only refused) and its refusals.</summary>
    private readonly record struct PortSeen(DateTimeOffset? At, string? Program, Refusals Refused)
    {
        /// <summary>This one (newer) merged with an older one that was not sent: the latest packet, the refusals added.</summary>
        public PortSeen After(PortSeen older) => At is null || (older.At is { } o && o > At)
            ? older with { Refused = Refused + older.Refused, Program = older.Program ?? Program }
            : this with { Refused = Refused + older.Refused };
    }

    /// <summary>QSO refused by the limit of the minute and by the one of the UTC day.</summary>
    private readonly record struct Refusals(int Minute, int Day)
    {
        public static Refusals operator +(Refusals a, Refusals b) => new(a.Minute + b.Minute, a.Day + b.Day);
    }

    private readonly record struct Counters(Refusals Refused, int Dropped, int StrayFailed)
    {
        public static Counters operator +(Counters a, Counters b) =>
            new(a.Refused + b.Refused, a.Dropped + b.Dropped, a.StrayFailed + b.StrayFailed);
    }
}
