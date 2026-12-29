using HamQso.UdpIngest.Ingest;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.UdpIngest.Tests;

/// <summary>/health "backend" (the Uptime Kuma keyword monitor) and the push: ok only while Supabase answered in the last two minutes.</summary>
public sealed class BackendStatusTests
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Never_answered_is_not_ok()
    {
        var backend = new BackendStatus(time);

        Assert.False(backend.IsOk);
        Assert.Equal("failing", backend.Health);
    }

    [Fact]
    public void Answered_two_minutes_ago_is_still_ok()
    {
        var backend = new BackendStatus(time);
        backend.Ok();
        time.Advance(TimeSpan.FromMinutes(2));

        Assert.True(backend.IsOk);
        Assert.Equal("ok", backend.Health);
    }

    [Fact]
    public void Silent_for_more_than_two_minutes_is_failing()
    {
        var backend = new BackendStatus(time);
        backend.Ok();
        time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));

        Assert.False(backend.IsOk);
        Assert.Equal("failing", backend.Health);
    }
}
