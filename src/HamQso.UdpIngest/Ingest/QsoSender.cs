using System.Text.Json;
using System.Text.Json.Nodes;

namespace HamQso.UdpIngest.Ingest;

/// <summary>When the backend last answered, for /health and the Uptime Kuma push.</summary>
internal sealed class BackendStatus(TimeProvider time)
{
    /// <summary>Longer than PortsRefresh (30 s), which asks the backend even when no QSO arrives.</summary>
    public static readonly TimeSpan OkFor = TimeSpan.FromMinutes(2);

    private long lastOkTicks;

    public DateTimeOffset? LastOk => Interlocked.Read(ref lastOkTicks) is var t and > 0 ? new DateTimeOffset(t, TimeSpan.Zero) : null;

    /// <summary>The backend answered in the last <see cref="OkFor"/>.</summary>
    public bool IsOk => LastOk is { } ok && time.GetUtcNow() - ok <= OkFor;

    /// <summary>"backend" of /health, the keyword of the Uptime Kuma monitor: "ok" or "failing".</summary>
    public string Health => IsOk ? "ok" : "failing";

    public void Ok() => Interlocked.Exchange(ref lastOkTicks, time.GetUtcNow().UtcTicks);
}

/// <summary>
/// F261: sends the QSO of the <see cref="QsoOutbox"/> to log_ingest_qso one by one, oldest first. Backend unreachable:
/// the QSO stays and is tried again every RetryInterval (sending one twice is harmless: the backend calls the second a
/// duplicate); after <see cref="FailuresBeforeRotating"/> failures in a row on the same QSO it goes to the end of the
/// line, so one QSO the backend keeps failing on does not hold up the others. Refused for good (4xx): dropped, counted
/// and reported. When the server stops, what is still waiting is written to SpoolPath and read back at the next start.
/// </summary>
internal sealed partial class QsoSender(
    QsoOutbox outbox,
    IIngestApi api,
    ErrorReporter errors,
    SeenTracker seen,
    BackendStatus backend,
    IngestOptions options,
    TimeProvider time,
    ILogger<QsoSender> logger) : BackgroundService
{
    internal const int FailuresBeforeRotating = 3;

    private readonly Dictionary<string, int> results = new(StringComparer.Ordinal);
    private PendingQso? failing;
    private int failures;

    public IReadOnlyDictionary<string, int> Results
    {
        get
        {
            lock (results) return new Dictionary<string, int>(results, StringComparer.Ordinal);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LoadSpool();
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!outbox.TryPeek(out var qso))
            {
                await outbox.WaitAsync(options.RetryInterval, time, stoppingToken).ConfigureAwait(false);
                continue;
            }
            if (!await SendAsync(qso, stoppingToken).ConfigureAwait(false))
            {
                Failed(qso);
                await Task.Delay(options.RetryInterval, time, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>One QSO; false when the backend is unreachable (the QSO stays first in line).</summary>
    internal async Task<bool> SendAsync(PendingQso qso, CancellationToken cancellationToken)
    {
        try
        {
            var result = await api.IngestQsoAsync(qso, cancellationToken).ConfigureAwait(false);
            backend.Ok();
            outbox.Remove(qso);
            Count(result);
            LogResult(logger, qso.Port, qso.Program, result);
            return true;
        }
        catch (BackendUnavailableException e)
        {
            errors.Report("log_ingest_backend_unavailable", "BackendUnavailable", e.Message, "QsoSender.SendAsync",
                new JsonObject { ["waiting"] = outbox.Count }, e.InnerException);
            return false;
        }
        catch (BackendRejectedException e)
        {
            outbox.Remove(qso);
            seen.Dropped(qso.Program, qso.Format);
            Count("dropped");
            errors.Report("log_ingest_qso_rejected", "BackendRejected", e.Message, "QsoSender.SendAsync",
                new JsonObject { ["program"] = qso.Program, ["format"] = qso.Format });
            return true;
        }
    }

    /// <summary>Counts the failures in a row on the oldest QSO; at the limit it goes to the end of the line.</summary>
    internal void Failed(PendingQso qso)
    {
        failures = ReferenceEquals(failing, qso) ? failures + 1 : 1;
        failing = qso;
        if (failures < FailuresBeforeRotating) return;
        outbox.MoveToBack(qso);
        failing = null;
        failures = 0;
    }

    private void Count(string result)
    {
        lock (results) results[result] = results.GetValueOrDefault(result) + 1;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        SaveSpool();
        // A QSO lost or a spool not written: said now, the housekeeping has already stopped.
        try
        {
            await errors.FlushAsync(api, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Out of time to stop: they stay in the log of the container.
        }
    }

    private void LoadSpool()
    {
        if (options.SpoolPath.Length == 0 || !File.Exists(options.SpoolPath)) return;
        int loaded = 0, unreadable = 0, full = 0;
        try
        {
            foreach (var line in File.ReadLines(options.SpoolPath))
            {
                if (line.Length == 0) continue;
                switch (ReadSpoolLine(line))
                {
                    case null:
                        unreadable++;
                        break;
                    case var qso when outbox.TryAdd(qso):
                        loaded++;
                        break;
                    default:
                        full++;
                        break;
                }
            }
            File.Delete(options.SpoolPath);
            LogSpool(logger, "read", loaded);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            errors.Report("log_ingest_spool_read", e.GetType().Name, e.Message, "QsoSender.LoadSpool",
                new JsonObject { ["loaded"] = loaded }, e);
            return;
        }
        if (unreadable + full > 0)
        {
            errors.Report("log_ingest_spool_read", "SpoolQsoLost",
                $"{unreadable + full} QSO of the spool not loaded ({unreadable} unreadable, {full} with the queue full)",
                "QsoSender.LoadSpool", new JsonObject { ["loaded"] = loaded, ["unreadable"] = unreadable, ["full"] = full });
        }
    }

    /// <summary>One line of the spool; null when it cannot be read (a line cut by a crash, a hand edit).</summary>
    internal static PendingQso? ReadSpoolLine(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<SpooledQso>(line) is { Qso: not null, Program: not null, Format: not null } s
                ? new PendingQso(s.Port, s.Program, s.Format, s.Qso, s.ReceivedAt)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SaveSpool()
    {
        var waiting = outbox.Snapshot();
        if (waiting.Length == 0) return;
        if (options.SpoolPath.Length == 0)
        {
            errors.Report("log_ingest_lost_on_stop", "QsoLost", $"{waiting.Length} QSO not sent when the server stopped (no SpoolPath)", "QsoSender.SaveSpool");
            return;
        }
        try
        {
            File.WriteAllLines(options.SpoolPath, waiting.Select(q =>
                JsonSerializer.Serialize(new SpooledQso(q.Port, q.Program, q.Format, q.Qso, q.ReceivedAt))));
            LogSpool(logger, "written", waiting.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            errors.Report("log_ingest_spool_write", e.GetType().Name, e.Message, "QsoSender.SaveSpool", exception: e);
        }
    }

    private sealed record SpooledQso(int Port, string Program, string Format, JsonObject? Qso, DateTimeOffset ReceivedAt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Port {Port} {Program}: {Result}")]
    private static partial void LogResult(ILogger logger, int port, string program, string result);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Spool {What}: {Count} QSO")]
    private static partial void LogSpool(ILogger logger, string what, int count);
}
