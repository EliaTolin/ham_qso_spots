namespace HamQso.Spots.Infrastructure.PskReporter;

/// <summary>
/// Configuration section "PskReporter": the live streams of who hears a station (GET /v1/psk, F346). They need no
/// secret. The address of the feed and its cap are in "Protection" (PskReporterHost and the others): one connection
/// serves both.
/// </summary>
public sealed class PskReporterOptions
{
    public const string Section = "PskReporter";

    /// <summary>Off: the streams open, empty, and say that the feed is down (a local run).</summary>
    public bool Enabled { get; set; }

    /// <summary>A stream ends after this long; the client opens a new one if needed.</summary>
    public TimeSpan MaxStreamDuration { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>An SSE comment this often keeps proxies from closing a quiet stream.</summary>
    public TimeSpan Heartbeat { get; set; } = TimeSpan.FromSeconds(15);
}
