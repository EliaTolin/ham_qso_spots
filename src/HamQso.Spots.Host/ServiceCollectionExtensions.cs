using HamQso.Spots.Application.Access;
using HamQso.Spots.Application.CallsignDirectory;
using HamQso.Spots.Application.Catalog;
using HamQso.Spots.Application.Dedup;
using HamQso.Spots.Application.Health;
using HamQso.Spots.Application.Ingestion;
using HamQso.Spots.Application.Proxy;
using HamQso.Spots.Application.Members;
using HamQso.Spots.Application.Protection;
using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Application.PskReporter;
using HamQso.Spots.Application.Rbn;
using HamQso.Spots.Application.Reading;
using HamQso.Spots.Application.Sending;
using HamQso.Spots.Application.StationSources;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Auth;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;
using HamQso.Spots.Infrastructure.Catalog;
using HamQso.Spots.Infrastructure.Http;
using HamQso.Spots.Infrastructure.Mqtt;
using HamQso.Spots.Infrastructure.Postgres;
using HamQso.Spots.Infrastructure.Profiles;
using HamQso.Spots.Infrastructure.Members;
using HamQso.Spots.Infrastructure.Protection;
using HamQso.Spots.Infrastructure.Proxy;
using HamQso.Spots.Infrastructure.PskReporter;
using HamQso.Spots.Infrastructure.Rbn;
using HamQso.Spots.Infrastructure.Sending;
using HamQso.Spots.Infrastructure.Sources;
using HamQso.Spots.Infrastructure.Sources.Telnet;
using HamQso.Spots.Infrastructure.StationSources;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HamQso.Spots.Host;

/// <summary>The composition root: every port gets its adapter here and nowhere else.</summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSpotsServer(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);

        services.AddOptions<ServerOptions>().BindConfiguration(ServerOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<TelnetOptions>().BindConfiguration(TelnetOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<MqttOptions>().BindConfiguration(MqttOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<SupabaseOptions>().BindConfiguration(SupabaseOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<DxSendOptions>().BindConfiguration(DxSendOptions.Section).ValidateDataAnnotations().ValidateOnStart();

        services.AddSingleton(NpgsqlDataSource.Create(configuration.GetConnectionString("Spots")
            ?? throw new InvalidOperationException("ConnectionStrings:Spots is missing")));
        services.AddSingleton<PostgresSpotStore>();
        services.AddSingleton<ISpotStore>(sp => sp.GetRequiredService<PostgresSpotStore>());
        services.AddSingleton<ISpotReader>(sp => sp.GetRequiredService<PostgresSpotStore>());
        services.AddSingleton<ISpotArchiveSchema>(sp => sp.GetRequiredService<PostgresSpotStore>());
        services.AddSingleton<ISpotAreasBackfill>(sp => sp.GetRequiredService<PostgresSpotStore>());
        services.AddSingleton<GetSpots>();
        services.AddSingleton<GetSpotOnFrequency>();
        services.AddSingleton<SearchSpots>();
        services.AddSingleton<SpotSearchLimiter>();
        services.AddSingleton<ISourceHealth>(sp => sp.GetRequiredService<SourceHealthRegistry>());
        services.AddSingleton<ISpotPublisher, MqttSpotPublisher>();
        // B532: without a time limit a silent Supabase holds the caller for 100 s, the default of .NET.
        services.AddSingleton<SupabaseTimeouts>();
        // Without the secret key (a local run) the alerts are off: see FeatureSwitches.
        if (!string.IsNullOrWhiteSpace(configuration[$"{SupabaseOptions.Section}:SecretKey"])) services.AddHttpClient<IAlertNotifier, SupabaseAlertNotifier>(c => c.Timeout = SupabaseAlertNotifier.ClientTimeout);
        else services.AddSingleton<IAlertNotifier, NullAlertNotifier>();
        // B538: one validator for the broker check and every REST call, so they share the keys.
        services.AddHttpClient<SupabaseJwtValidator>(c => c.Timeout = SupabaseJwtValidator.ClientTimeout);
        services.AddSingleton<ITokenValidator>(sp => sp.GetRequiredService<SupabaseJwtValidator>());
        services.AddSingleton<ISpotDeduplicator, InMemorySpotDeduplicator>();
        services.AddSingleton<AlertQueue>();
        services.AddSingleton<IngestSpots>();
        services.AddSingleton<SourceHealthRegistry>();

        services.AddHttpClient<IProfileReader, SupabaseProfileReader>();
        services.AddSingleton<IClusterSender, TelnetClusterSender>();
        services.AddSingleton<SpotRateLimiter>();
        services.AddSingleton(sp => FeatureSwitches.Sending(
            sp.GetRequiredService<IOptions<SupabaseOptions>>().Value.HasSecretKey,
            sp.GetRequiredService<IOptions<DxSendOptions>>().Value,
            sp.GetRequiredService<IHostEnvironment>().IsDevelopment()));
        services.AddSingleton<SendDxSpot>();

        services.AddApiCors();
        services.AddClientAddress(configuration);
        services.AddOptions<ProxyOptions>().BindConfiguration(ProxyOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton(ProxyAllowlist.Production);
        // Outbound (no cookies, no traceparent: B369), no automatic redirects (only same-host ones, by hand) and no
        // HttpClient logging: its request lines would carry query strings with keys.
        services.AddHttpClient<IUpstreamProxy, UpstreamProxy>(UpstreamProxy.ClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .AsOutbound(handler => handler.AllowAutoRedirect = false)
            .RemoveAllLoggers();
        services.AddSingleton<ProxyRateLimiter>();
        services.AddTransient<ForwardToUpstream>();

        services.AddOptions<RbnOptions>().BindConfiguration(RbnOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<RbnTelnetFeed>();
        services.AddSingleton<IRbnFeed>(sp => sp.GetRequiredService<RbnTelnetFeed>());
        services.AddSingleton<WatchRbn>();
        // B372: the coverage tests listening now, for the callsign protection (always: the RBN stream fills it).
        services.AddSingleton<OpenCoverageTests>();
        // F71: node list, skimmer activity, the skimmers listening on a band.
        services.AddSingleton<RbnNodeCatalog>();
        services.AddSingleton<LocateSkimmer>();
        services.AddSingleton<PostgresRbnStore>();
        services.AddSingleton<IRbnNodeStore>(sp => sp.GetRequiredService<PostgresRbnStore>());
        services.AddSingleton<IRbnActivityStore>(sp => sp.GetRequiredService<PostgresRbnStore>());
        services.AddHttpClient<IRbnNodeSource, HttpRbnNodeSource>(c => c.Timeout = HttpRbnNodeSource.ClientTimeout)
            .AsOutbound();
        services.AddSingleton<RefreshRbnNodes>();
        services.AddSingleton<RecordSkimmerActivity>();
        services.AddSingleton<GetListeningSkimmers>();
        services.AddSingleton<RbnSkimmersLimiter>();
        var rbnAlwaysOn = configuration.GetValue($"{RbnOptions.Section}:{nameof(RbnOptions.AlwaysOn)}", true);
        if (rbnAlwaysOn) services.AddHostedService<RbnWorker>();

        services.AddSingleton(sp =>
        {
            var mqtt = sp.GetRequiredService<IOptions<MqttOptions>>().Value;
            return new MqttAccess(sp.GetRequiredService<ITokenValidator>(), mqtt.Username, mqtt.Password);
        });

        foreach (var (feed, _, _) in SpotSourceFactory.Feeds)
        {
            services.AddHttpClient(feed.Name, c => SpotSourceFactory.ConfigureClient(feed, c))
                .AsOutbound();
        }
        services.AddSingleton<IEnumerable<ISpotSource>>(sp =>
        {
            var feeds = configuration.GetSection(FeedOptions.Section).Get<Dictionary<string, FeedOptions>>() ?? [];
            var http = sp.GetRequiredService<IHttpClientFactory>();
            var cluster = SpotSourceFactory.Create(
                sp.GetRequiredService<IOptions<TelnetOptions>>().Value,
                feeds,
                http.CreateClient,
                sp.GetRequiredService<TimeProvider>());
            // F183: the RBN skimmers among the sources, on the connection F71 keeps open (not in a local run).
            return rbnAlwaysOn ? [.. cluster, new RbnClusterSource(sp.GetRequiredService<IRbnFeed>())] : cluster;
        });

        // F53.3: the world reference catalog for the apps, rebuilt once a week
        // from HamQSO (needs the secret key; a local run serves none: 503).
        services.AddSingleton<CurrentReferenceCatalog>();
        if (!string.IsNullOrWhiteSpace(configuration[$"{SupabaseOptions.Section}:SecretKey"]))
        {
            services.AddHttpClient<IReferenceCatalogSource, SupabaseReferenceCatalogSource>(c => c.Timeout = TimeSpan.FromMinutes(2));
            services.AddSingleton<IReferenceCatalogStore, PostgresReferenceCatalogStore>();
            services.AddSingleton<RefreshReferenceCatalog>();
            services.AddHostedService<ReferenceCatalogWorker>();
        }

        AddCallsignProtection(services, configuration);
        AddPskReporter(services, configuration);
        AddCallsignDirectory(services, configuration);
        AddStationSources(services, configuration);

        // F172: which spotted stations use HamQSO (needs the secret key; a local run marks none).
        if (!string.IsNullOrWhiteSpace(configuration[$"{SupabaseOptions.Section}:SecretKey"]))
        {
            services.AddHttpClient<IHamqsoMemberSource, SupabaseHamqsoMembers>(c => c.Timeout = TimeSpan.FromSeconds(30));
            services.AddSingleton<HamqsoMemberRegistry>();
            services.AddHostedService<HamqsoMemberWorker>();
        }

        services.AddHostedService<IngestionWorker>();
        services.AddHostedService<AlertWorker>();
        services.AddHostedService<RetentionWorker>();
        services.AddHostedService<SpotAreasBackfillWorker>();
        services.AddHealthChecks().AddCheck<SourcesHealthCheck>("sources");
        return services;
    }

    /// <summary>
    /// F154: the national public registers imported once a week into <c>callsign_directory</c>. Every register is
    /// one <see cref="ICallsignRegistryProvider"/> in this array; off in a local run (CallsignDirectory:Enabled).
    /// </summary>
    private static void AddCallsignDirectory(IServiceCollection services, IConfiguration configuration)
    {
        // F155: the spots coming in read the table also when the imports are off (a local run: an empty table).
        services.AddSingleton<PostgresCallsignDirectoryStore>();
        services.AddSingleton<ICallsignDirectoryReader>(sp => sp.GetRequiredService<PostgresCallsignDirectoryStore>());
        if (!configuration.GetValue("CallsignDirectory:Enabled", false)) return;
        services.AddSingleton<ICallsignDirectoryStore>(sp => sp.GetRequiredService<PostgresCallsignDirectoryStore>());
        AddRegistry<FccRegistryProvider>(services);
        AddRegistry<MicRegistryProvider>(services);
        AddRegistry<AnatelRegistryProvider>(services);
        AddRegistry<BnetzaRegistryProvider>(services);
        AddRegistry<UkeRegistryProvider>(services);
        AddRegistry<SubtelRegistryProvider>(services);
        AddRegistry<TraficomRegistryProvider>(services);
        AddRegistry<NkomRegistryProvider>(services);
        AddRegistry<CtuRegistryProvider>(services);
        AddRegistry<AkosRegistryProvider>(services);
        AddRegistry<NmhhRegistryProvider>(services);
        services.AddSingleton<RefreshCallsignDirectory>();
        services.AddHostedService<CallsignDirectoryWorker>();
    }

    /// <summary>
    /// F257: the open data of the stations (LoTW, eQSL AG, PSKReporter, POTA). GET /v1/stations always reads the
    /// tables; the downloads and "stations" in /health only with Stations:Enabled (off in a local run). The sources get
    /// their own HttpClient with no header at all: nothing in the requests says HamQSO (rule of Elia).
    /// </summary>
    private static void AddStationSources(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IStationSourceStore, PostgresStationSourceStore>();
        services.AddSingleton<PotaQueue>();
        services.AddSingleton<GetStationData>();
        services.AddSingleton<StationLookupLimiter>();
        if (!configuration.GetValue("Stations:Enabled", false)) return;
        services.AddHttpClient<IStationSourceFeeds, StationSourceFeeds>(StationSourceFeeds.Configure)
            .AsOutbound()
            .RemoveAllLoggers();
        services.AddSingleton<RefreshStationLists>();
        services.AddSingleton<PollPskReporter>();
        services.AddSingleton<RefreshPotaProfiles>();
        services.AddHostedService<StationSourcesWorker>();
        services.AddHostedService<PskReporterLocatorWorker>();
        services.AddHostedService<PotaProfileWorker>();
        services.AddHealthChecks().AddCheck<StationsHealthCheck>(StationsHealthCheck.Name);
    }

    private static void AddRegistry<TProvider>(IServiceCollection services)
        where TProvider : CallsignRegistryProvider
    {
        services.AddHttpClient<TProvider>(CallsignRegistryProvider.ConfigureClient)
            .AsOutbound();
        services.AddSingleton<ICallsignRegistryProvider>(sp => sp.GetRequiredService<TProvider>());
    }

    /// <summary>
    /// F107, callsign protection: off unless Protection:Enabled and the secret key are set (a local run touches
    /// neither Supabase nor PSKReporter). PSKReporter has its own flag, Protection:PskReporterEnabled.
    /// </summary>
    private static void AddCallsignProtection(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ProtectionOptions>().BindConfiguration(ProtectionOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        var options = configuration.GetSection(ProtectionOptions.Section).Get<ProtectionOptions>() ?? new ProtectionOptions();
        if (!options.Enabled || string.IsNullOrWhiteSpace(configuration[$"{SupabaseOptions.Section}:SecretKey"])) return;

        services.AddSingleton<UseAggregator>();
        services.AddSingleton(new ProtectionLimits());
        services.AddHttpClient<IProtectedCallsignSource, SupabaseProtectedCallsigns>();
        services.AddHttpClient<IProtectionUplink, SupabaseProtectionUplink>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<ProtectedCallsignRegistry>();
        services.AddSingleton<ProtectionCollector>();
        services.AddSingleton<IProtectionTap>(sp => sp.GetRequiredService<ProtectionCollector>());
        services.AddSingleton<IProtectionProbe, SkimmerProbe>();
        services.AddSingleton<IProtectionProbe, SpotProbe>();
        if (options.PskReporterEnabled)
        {
            services.AddSingleton<IPskListener>(sp => sp.GetRequiredService<ProtectionCollector>());
            services.AddSingleton<IProtectionProbe, PskReporterProbe>();
        }
        services.AddSingleton<ProtectionDispatcher>();
        services.AddHostedService<ProtectionWorker>();
    }

    /// <summary>
    /// F346: who hears a station now (GET /v1/psk), with its own switch, PskReporter:Enabled, and no secret. The one
    /// connection to PSKReporter runs when somebody listens: these streams, the protection, or both. After
    /// <see cref="AddCallsignProtection"/>: the listener registered first has the first places under the cap.
    /// </summary>
    private static void AddPskReporter(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PskReporterOptions>().BindConfiguration(PskReporterOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<PskHearings>();
        services.AddSingleton<WatchPsk>();
        services.AddTransient<ProtectedCallsignAccess>();
        if (configuration.GetValue($"{PskReporterOptions.Section}:{nameof(PskReporterOptions.Enabled)}", false))
        {
            services.AddSingleton<IPskListener>(sp => sp.GetRequiredService<PskHearings>());
            services.AddSingleton<IPskFeed>(sp => sp.GetRequiredService<PskReporterFeed>());
        }
        else
        {
            services.AddSingleton<IPskFeed, NoPskFeed>();
        }
        if (services.All(s => s.ServiceType != typeof(IPskListener))) return;
        services.AddSingleton<PskReporterFeed>();
        services.AddHostedService<PskReporterWorker>();
    }
}
