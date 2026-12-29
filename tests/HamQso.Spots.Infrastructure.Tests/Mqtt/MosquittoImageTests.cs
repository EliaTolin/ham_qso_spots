using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using HamQso.Spots.Infrastructure.Auth;
using MQTTnet;

namespace HamQso.Spots.Infrastructure.Tests.Mqtt;

/// <summary>B21: on Coolify nothing from the repo is mounted, so the image must carry its configuration.</summary>
public sealed class MosquittoImageTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "compose.yaml"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public async Task The_Mosquitto_image_starts_with_its_own_configuration_and_refuses_anonymous_clients()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var mosquitto = Broker(await ImageAsync(ct)).Build();
        await mosquitto.StartAsync(ct);

        Assert.Equal(MqttClientConnectResultCode.NotAuthorized, await ConnectAsync(mosquitto, new MqttClientOptionsBuilder(), ct));
    }

    /// <summary>
    /// B538: the access that finds Supabase silent gets its answer from the server after the time limit of the keys (5 s,
    /// B532). Mosquitto must still be waiting, or it refuses a user in order.
    /// </summary>
    [Fact]
    public async Task B538_Mosquitto_waits_for_an_access_check_that_lasts_as_long_as_the_limit_of_the_keys()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var network = new NetworkBuilder().Build();
        await using var server = new ContainerBuilder("postgres:17-alpine")
            .WithNetwork(network)
            .WithNetworkAliases("server")
            .WithResourceMapping(Encoding.UTF8.GetBytes(SlowYes), "/slow-yes.sh")
            .WithEntrypoint("nc", "-lk", "-p", "8081", "-e", "sh", "/slow-yes.sh")
            .Build();
        await server.StartAsync(ct);
        await using var mosquitto = Broker(await ImageAsync(ct)).WithNetwork(network).Build();
        await mosquitto.StartAsync(ct);

        Assert.Equal(MqttClientConnectResultCode.Success, await ConnectAsync(mosquitto, new MqttClientOptionsBuilder().WithCredentials("app", "token"), ct));
    }

    /// <summary>The spots server that says yes to every request, a little after the time limit of the keys.</summary>
    private static readonly string SlowYes = $$"""
        while read -r line; do
          line=$(printf '%s' "$line" | tr -d '\r')
          case "$line" in [Cc]ontent-[Ll]ength:*) length=${line#*: } ;; '') break ;; esac
        done
        head -c "${length:-0}" > /dev/null
        sleep {{SupabaseJwtValidator.ClientTimeout.TotalSeconds + 0.5}}
        printf 'HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n'
        """;

    private static async Task<IImage> ImageAsync(CancellationToken ct)
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(RepoRoot(), "deploy", "mosquitto"))
            .WithDockerfile("Dockerfile")
            .WithName($"hamqso-mosquitto-test:{Guid.NewGuid():N}")
            .WithCleanUp(true)
            .Build();
        await image.CreateAsync(ct);
        return image;
    }

    private static ContainerBuilder Broker(IImage image) => new ContainerBuilder(image)
        .WithPortBinding(1883, true)
        .WithPortBinding(9001, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(1883).UntilInternalTcpPortIsAvailable(9001));

    private static async Task<MqttClientConnectResultCode> ConnectAsync(IContainer mosquitto, MqttClientOptionsBuilder options, CancellationToken ct)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        // MQTTnet 5 returns the refusal as a result code, it does not throw.
        var result = await client.ConnectAsync(options.WithTcpServer(mosquitto.Hostname, mosquitto.GetMappedPublicPort(1883)).WithTimeout(TimeSpan.FromSeconds(10)).Build(), ct);
        return result.ResultCode;
    }
}
