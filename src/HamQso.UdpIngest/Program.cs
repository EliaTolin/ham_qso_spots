using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Http;
using HamQso.UdpIngest;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Limits;
using HamQso.UdpIngest.Udp;
using System.Net.NetworkInformation;
using Microsoft.Extensions.Options;

// F261: udp.hamqso.app. Receives the QSO that the logging programs (WSJT-X, JTDX, MSHV, N1MM Logger+, GridTracker,
// JTAlert, JS8Call, ...) send by UDP to the personal port of a HamQSO account, and logs them with log_ingest_qso.
// It never answers a packet. Only /health, on 127.0.0.1 and on the address of the proxy (https://udp.hamqso.app/health).
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOptions<IngestOptions>().BindConfiguration(IngestOptions.Section).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<SupabaseOptions>().BindConfiguration(SupabaseOptions.Section)
    .Validate(o => o.HasSecretKey, "Supabase:SecretKey is required (SUPABASE_SECRET_KEY)").ValidateOnStart();
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<IngestOptions>>().Value);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new IngestLimits(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IngestOptions>()));
builder.Services.AddSingleton<PortDirectory>();
builder.Services.AddSingleton<PacketStats>();
builder.Services.AddSingleton<QsoOutbox>();
builder.Services.AddSingleton<SeenTracker>();
builder.Services.AddSingleton<ErrorReporter>();
builder.Services.AddSingleton<BackendStatus>();
builder.Services.AddSingleton<StraySender>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StraySender>());
builder.Services.AddSingleton<SampleSender>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SampleSender>());
builder.Services.AddSingleton<PacketHandler>();
// Both clients call only our own services (Supabase, Uptime Kuma): the handler of the spots server all the same (B361).
builder.Services.AddHttpClient<IIngestApi, SupabaseIngestApi>(c => c.Timeout = TimeSpan.FromSeconds(15)).AsOutbound();
builder.Services.AddHttpClient(HousekeepingWorker.PushClient, c => c.Timeout = TimeSpan.FromSeconds(10)).AsOutbound();
// Hosted services stop in reverse order: the sender is registered first so it stops last, after the listener has
// stopped adding QSOs, and its spool holds everything still waiting.
builder.Services.AddSingleton<QsoSender>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<QsoSender>());
builder.Services.AddSingleton<UdpListener>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UdpListener>());
builder.Services.AddHostedService<HousekeepingWorker>();

var health = builder.Configuration.GetValue($"{IngestOptions.Section}:{nameof(IngestOptions.HealthPort)}", 18261);
var healthAddresses = builder.Configuration.GetValue($"{IngestOptions.Section}:{nameof(IngestOptions.HealthAddresses)}", "") ?? "";
var hostAddresses = NetworkInterface.GetAllNetworkInterfaces().SelectMany(i => i.GetIPProperties().UnicastAddresses).Select(a => a.Address).ToList();
builder.WebHost.UseUrls([.. HealthUrls.For(healthAddresses, health, hostAddresses, out var healthSkipped)]);

var app = builder.Build();
if (healthSkipped.Count > 0)
{
    HealthUrls.LogSkipped(app.Logger, string.Join(", ", healthSkipped));
}
app.MapGet("/health", (UdpListener listener, PortDirectory ports, QsoOutbox outbox, BackendStatus backend, PacketStats stats, QsoSender sender, StraySender strays, SampleSender samples, ErrorReporter errors) =>
{
    var body = new Dictionary<string, object?>
    {
        ["udp_ports_open"] = listener.OpenPorts,
        ["active_ports"] = ports.Count,
        ["ports_loaded"] = ports.Loaded,
        ["waiting"] = outbox.Count,
        ["strays_waiting"] = strays.Waiting,
        ["samples_waiting"] = samples.Waiting,
        ["errors_waiting"] = errors.Waiting,
        ["backend"] = backend.Health,
        ["backend_ok_at"] = backend.LastOk,
        ["packets"] = stats.Snapshot(),
        ["results"] = sender.Results,
        ["version"] = ErrorReporter.Version,
    };
    return listener.OpenPorts > 0 ? Results.Json(body) : Results.Json(body, statusCode: 503);
});
app.Run();
