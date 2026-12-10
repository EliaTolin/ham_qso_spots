using System.Text.Json.Nodes;

namespace HamQso.UdpIngest.Ingest;

/// <summary>A QSO read from a packet, to log on the account of <see cref="Port"/>.</summary>
internal sealed record PendingQso(int Port, string Program, string Format, JsonObject Qso, DateTimeOffset ReceivedAt);

/// <summary>The backend could not be reached (network, timeout, 5xx, key refused): the call is retried later.</summary>
internal sealed class BackendUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The backend refused the call for good (4xx): retrying would not help.</summary>
internal sealed class BackendRejectedException(string message) : Exception(message);

/// <summary>The backend functions of F261 (service_role only), and the error tracking.</summary>
internal interface IIngestApi
{
    /// <summary>log_ports_active: the ports with an account that can log.</summary>
    Task<IReadOnlySet<int>> ActivePortsAsync(CancellationToken cancellationToken);

    /// <summary>log_ingest_qso: the result (saved, duplicate, refused_...).</summary>
    Task<string> IngestQsoAsync(PendingQso qso, CancellationToken cancellationToken);

    /// <summary>log_ingest_stray: the kind of alert (old, wrong) or null when nobody is to be told.</summary>
    Task<string?> StrayAsync(StrayQso stray, CancellationToken cancellationToken);

    /// <summary>log_ports_seen: last packet of the ports and counters of what never reached the backend.</summary>
    Task SeenAsync(JsonObject seen, CancellationToken cancellationToken);

    /// <summary>error_ingest_server: errors to the error tracking (idempotent by id).</summary>
    Task ReportErrorsAsync(JsonArray errors, CancellationToken cancellationToken);
}
