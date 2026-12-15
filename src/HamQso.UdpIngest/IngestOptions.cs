using System.ComponentModel.DataAnnotations;

namespace HamQso.UdpIngest;

/// <summary>Configuration section "Ingest" (environment: Ingest__FirstPort, ...).</summary>
internal sealed class IngestOptions
{
    public const string Section = "Ingest";

    /// <summary>The personal ports (private.log_port_first/last of the backend).</summary>
    [Range(1024, 65535)]
    public int FirstPort { get; set; } = 20000;

    [Range(1024, 65535)]
    public int LastPort { get; set; } = 29999;

    /// <summary>The address to listen on: "::" (IPv6 and IPv4) falls back to 0.0.0.0 when the host has no IPv6.</summary>
    public string BindAddress { get; set; } = "::";

    [Range(1, 1_000_000)]
    public int GlobalPacketsPerSecond { get; set; } = 5000;

    [Range(1, 100_000)]
    public int PortPacketsPerMinute { get; set; } = 600;

    [Range(1, 10_000)]
    public int PortQsosPerMinute { get; set; } = 30;

    /// <summary>
    /// B437: a log of up to 20,000 QSO sent at PortQsosPerMinute fits in one UTC day (5000 stopped F5PBG's); a whole
    /// log goes through the ADIF import.
    /// </summary>
    [Range(1, 1_000_000)]
    public int PortQsosPerDay { get; set; } = 20_000;

    [Range(1, 1000)]
    public int AddressMaxPorts { get; set; } = 5;

    public TimeSpan AddressBlock { get; set; } = TimeSpan.FromHours(24);

    [Range(1000, 10_000_000)]
    public int MaxTrackedAddresses { get; set; } = 200_000;

    /// <summary>QSO waiting for the backend (it does not answer): past this, the newest are dropped and counted.</summary>
    [Range(1, 1_000_000)]
    public int MaxPending { get; set; } = 10_000;

    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan PortsRefresh { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan SeenFlush { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// File where the QSO still waiting are written when the server stops, and read back when it starts (a volume):
    /// a restart while the backend is unreachable loses nothing. Empty: not kept.
    /// </summary>
    public string SpoolPath { get; set; } = "";

    /// <summary>Uptime Kuma push URL, called every minute while the backend answers. Empty: off.</summary>
    public string PushUrl { get; set; } = "";

    /// <summary>The /health port, on 127.0.0.1 and <see cref="HealthAddresses"/> (the container runs on the host network).</summary>
    [Range(1024, 65535)]
    public int HealthPort { get; set; } = 18261;

    /// <summary>
    /// Addresses of the host where /health listens besides 127.0.0.1, comma separated: the one the proxy reaches
    /// (docker0, host.docker.internal of coolify-proxy) for https://udp.hamqso.app/health. Never 0.0.0.0 or ::.
    /// </summary>
    public string HealthAddresses { get; set; } = "";
}
