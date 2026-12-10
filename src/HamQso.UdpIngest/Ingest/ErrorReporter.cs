using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace HamQso.UdpIngest.Ingest;

/// <summary>
/// F261: the errors of the server go to our error tracking (error_ingest_server, function "log_ingest"), never to
/// an outside SDK. The same fingerprint is sent at most once every 10 minutes (the next one says how many were
/// held, <c>repeats</c>). Errors wait in memory while the backend is unreachable and are sent when it answers again
/// (each has its id: sending one twice records it once). Every error is also logged.
/// </summary>
internal sealed partial class ErrorReporter(TimeProvider time, ILogger<ErrorReporter> logger)
{
    public const string FunctionName = "log_ingest";
    public const int MaxWaiting = 200;
    public static readonly TimeSpan Dedupe = TimeSpan.FromMinutes(10);

    /// <summary>The version of the build, at most 40 characters (the limit of server_version).</summary>
    public static readonly string Version = Bounded(
        typeof(ErrorReporter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev");

    /// <summary>
    /// error_issues takes a fingerprint of 16 to 64 hex digits: the SHA-256 of the code (as log_ingest_count does in
    /// the database for log_port_refused_many). The code itself goes in the context, readable in the backoffice.
    /// </summary>
    public static string Fingerprint(string code) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    private static string Bounded(string version) => version.Length <= 40 ? version : version[..40];

    private readonly Lock gate = new();
    private readonly Dictionary<string, (DateTimeOffset At, int Held)> sent = new(StringComparer.Ordinal);
    private readonly List<JsonObject> waiting = [];

    public int Waiting
    {
        get
        {
            lock (gate) return waiting.Count;
        }
    }

    public void Report(string fingerprint, string type, string message, string culprit, JsonObject? context = null, Exception? exception = null, bool fatal = false)
    {
        LogError(logger, exception, fingerprint, message);
        var now = time.GetUtcNow();
        lock (gate)
        {
            var repeats = 0;
            if (sent.TryGetValue(fingerprint, out var last))
            {
                if (now - last.At < Dedupe)
                {
                    sent[fingerprint] = (last.At, last.Held + 1);
                    return;
                }
                repeats = last.Held;
            }
            sent[fingerprint] = (now, 0);
            if (waiting.Count >= MaxWaiting) waiting.RemoveAt(0);
            waiting.Add(new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString(),
                ["ts"] = now.ToString("O"),
                ["function_name"] = FunctionName,
                ["request"] = "udp",
                ["server_version"] = Version,
                ["fingerprint"] = Fingerprint(fingerprint),
                ["type"] = type,
                ["message"] = message,
                ["culprit"] = culprit,
                ["fatal"] = fatal,
                ["stack"] = exception?.ToString(),
                ["context"] = WithCode(context, fingerprint),
                ["repeats"] = repeats,
            });
        }
    }

    private static JsonObject WithCode(JsonObject? context, string code)
    {
        var c = context ?? [];
        c["code"] = code;
        return c;
    }

    /// <summary>Sends the waiting errors; kept for the next time when the backend does not take them.</summary>
    public async Task FlushAsync(IIngestApi api, CancellationToken cancellationToken)
    {
        JsonObject[] batch;
        lock (gate) batch = [.. waiting];
        if (batch.Length == 0) return;
        try
        {
            await api.ReportErrorsAsync(new JsonArray([.. batch.Select(e => (JsonNode)e.DeepClone())]), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is BackendUnavailableException or BackendRejectedException)
        {
            LogNotSent(logger, batch.Length, e.Message);
            return;
        }
        lock (gate)
        {
            foreach (var e in batch) waiting.Remove(e);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Fingerprint}: {Message}")]
    private static partial void LogError(ILogger logger, Exception? exception, string fingerprint, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} errors not sent to the error tracking yet: {Reason}")]
    private static partial void LogNotSent(ILogger logger, int count, string reason);
}
