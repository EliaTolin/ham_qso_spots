using System.Net;
using System.Net.Sockets;

namespace HamQso.UdpIngest;

/// <summary>
/// Where /health listens. Always 127.0.0.1 (the healthcheck of the container); in addition the addresses of
/// <see cref="IngestOptions.HealthAddresses"/> that this host has, so the proxy can serve https://udp.hamqso.app/health.
/// The container runs on the host network, so every interface (0.0.0.0, ::) is refused: the port must never be on the
/// internet. An address the host does not have is skipped (Kestrel would not start, and the UDP ports with it).
/// </summary>
internal static partial class HealthUrls
{
    public static IReadOnlyList<string> For(string addresses, int port, IReadOnlyCollection<IPAddress> local, out IReadOnlyList<string> skipped)
    {
        var listen = new List<IPAddress> { IPAddress.Loopback };
        var refused = new List<string>();
        foreach (var raw in addresses.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!IPAddress.TryParse(raw, out var ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            {
                refused.Add(raw);
            }
            else if (listen.Contains(ip))
            {
                continue;
            }
            else if (local.Contains(ip))
            {
                listen.Add(ip);
            }
            else
            {
                refused.Add(raw);
            }
        }

        skipped = refused;
        return listen.Select(ip => $"http://{(ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString())}:{port}").ToList();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "/health not on {Addresses}: not an address of this host, or every interface")]
    public static partial void LogSkipped(ILogger logger, string addresses);
}
