using HamQso.UdpIngest;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Limits;
using HamQso.UdpIngest.Udp;
using Microsoft.Extensions.Options;

// F261: udp.hamqso.app. Receives the QSO that the logging programs (WSJT-X, JTDX, MSHV, N1MM Logger+, GridTracker,
// JTAlert, JS8Call, ...) send by UDP to the personal port of a HamQSO account, and logs them with log_ingest_qso.
// It never answers a packet. Only /health, on 127.0.0.1.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOptions<IngestOptions>().BindConfiguration(IngestOptions.Section).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<SupabaseOptions>().BindConfiguration(SupabaseOptions.Section)
    .Validate(o => !string.IsNullOrWhiteSpace(o.SecretKey), "Supabase:SecretKey is required (SUPABASE_SECRET_KEY)").ValidateOnStart();
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<IngestOptions>>().Value);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new IngestLimits(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IngestOptions>()));
builder.Services.AddSingleton<PortDirectory>();
builder.Services.AddSingleton<PacketStats>();
builder.Services.AddSingleton<QsoOutbox>();
builder.Services.AddSingleton<SeenTracker>();
builder.Services.AddSingleton<ErrorReporter>();
builder.Services.AddSingleton<BackendStatus>();
builder.Services.AddSingleton<PacketHandler>();
// Both clients call only our own services (Supabase, Uptime Kuma): no cookies, no trace headers all the same.
static SocketsHttpHandler QuietHandler() => new() { UseCookies = false, ActivityHeadersPropagator = null };
builder.Services.AddHttpClient<IIngestApi, SupabaseIngestApi>(c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(QuietHandler);
builder.Services.AddHttpClient(HousekeepingWorker.PushClient, c => c.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(QuietHandler);
// Hosted services stop in reverse order: the sender is registered first so it stops last, after the listener has
// stopped adding QSOs, and its spool holds everything still waiting.
builder.Services.AddSingleton<QsoSender>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<QsoSender>());
builder.Services.AddSingleton<UdpListener>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UdpListener>());
builder.Services.AddHostedService<HousekeepingWorker>();

var health = builder.Configuration.GetValue($"{IngestOptions.Section}:{nameof(IngestOptions.HealthPort)}", 18261);
builder.WebHost.UseUrls($"http://127.0.0.1:{health}");

var app = builder.Build();
app.MapGet("/health", (UdpListener listener, PortDirectory ports, QsoOutbox outbox, BackendStatus backend, PacketStats stats, QsoSender sender, ErrorReporter errors) =>
{
    var body = new Dictionary<string, object?>
    {
        ["udp_ports_open"] = listener.OpenPorts,
        ["active_ports"] = ports.Count,
        ["ports_loaded"] = ports.Loaded,
        ["waiting"] = outbox.Count,
        ["errors_waiting"] = errors.Waiting,
        ["backend_ok_at"] = backend.LastOk,
        ["packets"] = stats.Snapshot(),
        ["results"] = sender.Results,
        ["version"] = ErrorReporter.Version,
    };
    return listener.OpenPorts > 0 ? Results.Json(body) : Results.Json(body, statusCode: 503);
});
app.Run();
