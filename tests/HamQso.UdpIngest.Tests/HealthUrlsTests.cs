using System.Net;

namespace HamQso.UdpIngest.Tests;

// /health of udp.hamqso.app: on 127.0.0.1 (the healthcheck of the container) and on the address the proxy reaches
// (docker0, host.docker.internal of coolify-proxy), never on every interface of a host that is on the internet.
public class HealthUrlsTests
{
    private static readonly IPAddress[] Host = [IPAddress.Loopback, IPAddress.Parse("10.0.0.122"), IPAddress.Parse("10.0.1.1")];

    [Fact]
    public void Default_is_loopback_only()
    {
        var urls = HealthUrls.For("", 18261, Host, out var skipped);

        Assert.Equal(["http://127.0.0.1:18261"], urls);
        Assert.Empty(skipped);
    }

    [Fact]
    public void The_proxy_address_is_added_to_loopback()
    {
        var urls = HealthUrls.For("127.0.0.1,10.0.1.1", 18261, Host, out var skipped);

        Assert.Equal(["http://127.0.0.1:18261", "http://10.0.1.1:18261"], urls);
        Assert.Empty(skipped);
    }

    [Fact]
    public void Loopback_is_kept_even_when_not_listed()
    {
        var urls = HealthUrls.For("10.0.1.1", 18261, Host, out _);

        Assert.Equal(["http://127.0.0.1:18261", "http://10.0.1.1:18261"], urls);
    }

    [Fact]
    public void An_address_the_host_does_not_have_is_skipped_and_the_service_still_starts()
    {
        var urls = HealthUrls.For("127.0.0.1, 10.0.9.1", 18261, Host, out var skipped);

        Assert.Equal(["http://127.0.0.1:18261"], urls);
        Assert.Equal(["10.0.9.1"], skipped);
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("*")]
    [InlineData("not-an-ip")]
    public void Every_interface_or_garbage_is_refused(string address)
    {
        var urls = HealthUrls.For($"127.0.0.1;{address}", 18261, Host, out var skipped);

        Assert.Equal(["http://127.0.0.1:18261"], urls);
        Assert.Equal([address], skipped);
    }

    [Fact]
    public void Duplicates_listen_once()
    {
        var urls = HealthUrls.For("10.0.1.1,10.0.1.1,127.0.0.1", 18261, Host, out _);

        Assert.Equal(["http://127.0.0.1:18261", "http://10.0.1.1:18261"], urls);
    }

    [Fact]
    public void Loopback_listed_is_never_reported_as_skipped()
    {
        var urls = HealthUrls.For("127.0.0.1,10.0.1.1", 18261, [IPAddress.Parse("10.0.1.1")], out var skipped);

        Assert.Equal(["http://127.0.0.1:18261", "http://10.0.1.1:18261"], urls);
        Assert.Empty(skipped);
    }
}
