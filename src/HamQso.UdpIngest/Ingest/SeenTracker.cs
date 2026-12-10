using System.Text.Json.Nodes;

namespace HamQso.UdpIngest.Ingest;

/// <summary>
/// What log_ports_seen receives once a minute: the last packet of a known format of each port (the app shows
/// "program connected"), and the QSO that never reached log_ingest_qso (over the limits, or dropped), by program
/// and format. Kept and sent again when the backend does not answer.
/// </summary>
internal sealed class SeenTracker
{
    private readonly Lock gate = new();
    private readonly Dictionary<int, (DateTimeOffset At, string Program)> ports = [];
    private readonly Dictionary<(string Program, string Format), (int RefusedLimit, int Dropped)> counters = [];

    public void Packet(int port, string program, DateTimeOffset at)
    {
        lock (gate) ports[port] = (at, program);
    }

    public void RefusedLimit(string program, string format) => Count(program, format, 1, 0);

    public void Dropped(string program, string format) => Count(program, format, 0, 1);

    private void Count(string program, string format, int refusedLimit, int dropped)
    {
        lock (gate)
        {
            var c = counters.GetValueOrDefault((program, format));
            counters[(program, format)] = (c.RefusedLimit + refusedLimit, c.Dropped + dropped);
        }
    }

    /// <summary>Sends what was seen since the last time; on failure it is merged back for the next one.</summary>
    public async Task FlushAsync(IIngestApi api, CancellationToken cancellationToken)
    {
        KeyValuePair<int, (DateTimeOffset At, string Program)>[] seenPorts;
        KeyValuePair<(string Program, string Format), (int RefusedLimit, int Dropped)>[] seenCounters;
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
            ["ports"] = new JsonArray([.. seenPorts.Select(p => (JsonNode)new JsonObject
            {
                ["port"] = p.Key, ["at"] = p.Value.At.ToString("O"), ["program"] = p.Value.Program,
            })]),
            ["counters"] = new JsonArray([.. seenCounters.Select(c => (JsonNode)new JsonObject
            {
                ["program"] = c.Key.Program, ["format"] = c.Key.Format,
                ["refused_limit"] = c.Value.RefusedLimit, ["dropped"] = c.Value.Dropped,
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
                    if (!ports.TryGetValue(port, out var newer) || newer.At < value.At) ports[port] = value;
                }
                foreach (var (key, value) in seenCounters)
                {
                    var c = counters.GetValueOrDefault(key);
                    counters[key] = (c.RefusedLimit + value.RefusedLimit, c.Dropped + value.Dropped);
                }
            }
            throw;
        }
    }
}
