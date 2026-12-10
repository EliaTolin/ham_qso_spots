global using static HamQso.UdpIngest.Tests.Reported;
using System.Text.Json.Nodes;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Limits;
using HamQso.UdpIngest.Udp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.UdpIngest.Tests;

/// <summary>The code of a reported error, after checking that its fingerprint is the one error_issues takes.</summary>
internal static class Reported
{
    public static string? Code(JsonObject error)
    {
        var code = (string?)error["context"]?["code"];
        Assert.NotNull(code);
        Assert.Matches("^[0-9a-f]{64}$", (string?)error["fingerprint"]);
        Assert.Equal(ErrorReporter.Fingerprint(code), (string?)error["fingerprint"]);
        Assert.InRange(((string?)error["server_version"])!.Length, 1, 40);
        return code;
    }
}

/// <summary>The backend of the tests: answers, refuses or is unreachable as the test says, and records the calls.</summary>
internal sealed class FakeIngestApi : IIngestApi
{
    public List<PendingQso> Ingested { get; } = [];
    public List<JsonObject> Seen { get; } = [];
    public List<JsonObject> Errors { get; } = [];
    public HashSet<int> Active { get; set; } = [];

    /// <summary>What the next calls do: null answers, otherwise the exception thrown.</summary>
    public Func<Exception?> Fail { get; set; } = () => null;

    public string Result { get; set; } = "saved";

    public Task<IReadOnlySet<int>> ActivePortsAsync(CancellationToken cancellationToken)
    {
        Throw();
        return Task.FromResult<IReadOnlySet<int>>(Active);
    }

    public Task<string> IngestQsoAsync(PendingQso qso, CancellationToken cancellationToken)
    {
        Throw();
        Ingested.Add(qso);
        return Task.FromResult(Result);
    }

    public Task SeenAsync(JsonObject seen, CancellationToken cancellationToken)
    {
        Throw();
        Seen.Add(seen);
        return Task.CompletedTask;
    }

    public Task ReportErrorsAsync(JsonArray errors, CancellationToken cancellationToken)
    {
        Throw();
        Errors.AddRange(errors.Select(e => e!.AsObject()));
        return Task.CompletedTask;
    }

    private void Throw()
    {
        if (Fail() is { } e) throw e;
    }
}

/// <summary>The pieces of the server wired as Program.cs does, on a fake clock.</summary>
internal sealed class Server
{
    public Server(IngestOptions? options = null)
    {
        Options = options ?? new IngestOptions();
        Limits = new IngestLimits(Time, Options);
        Outbox = new QsoOutbox(Options);
        Errors = new ErrorReporter(Time, NullLogger<ErrorReporter>.Instance);
        Handler = new PacketHandler(Limits, Directory, Outbox, Seen, Stats, Errors, Time);
    }

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
    public IngestOptions Options { get; }
    public IngestLimits Limits { get; }
    public PortDirectory Directory { get; } = new();
    public QsoOutbox Outbox { get; }
    public SeenTracker Seen { get; } = new();
    public PacketStats Stats { get; } = new();
    public ErrorReporter Errors { get; }
    public PacketHandler Handler { get; }
    public FakeIngestApi Api { get; } = new();

    public QsoSender Sender() => new(Outbox, Api, Errors, Seen, new BackendStatus(Time), Options, Time, NullLogger<QsoSender>.Instance);
}
