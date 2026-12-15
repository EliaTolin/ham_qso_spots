using System.Net;
using HamQso.UdpIngest.Limits;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.UdpIngest.Tests;

public class IngestLimitsTests
{
    private static readonly IPAddress Home = IPAddress.Parse("192.0.2.10");

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));

    private IngestLimits Limits(Action<IngestOptions>? set = null)
    {
        var options = new IngestOptions();
        set?.Invoke(options);
        return new IngestLimits(time, options);
    }

    [Fact]
    public void WSJTX_at_a_status_a_second_is_never_limited()
    {
        var limits = Limits();

        for (var s = 0; s < 3600; s++)
        {
            Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20001, Home));
            time.Advance(TimeSpan.FromSeconds(1));
        }
    }

    [Fact]
    public void A_port_flooded_past_600_packets_a_minute_drops_the_rest_until_the_next_minute()
    {
        var limits = Limits();

        var verdicts = Enumerable.Range(0, 700).Select(_ => limits.TryPacket(20001, Home)).ToArray();

        Assert.Equal(600, verdicts.Count(v => v == PacketVerdict.Accepted));
        Assert.All(verdicts[600..], v => Assert.Equal(PacketVerdict.PortFlood, v));
        Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20002, IPAddress.Parse("192.0.2.11")));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20001, Home));
    }

    [Fact]
    public void Past_the_global_limit_a_second_every_packet_is_dropped_until_the_next_second()
    {
        var limits = Limits(o => o.GlobalPacketsPerSecond = 10);

        var verdicts = Enumerable.Range(0, 15).Select(i => limits.TryPacket(20000 + i, IPAddress.Parse($"198.51.100.{i}"))).ToArray();

        Assert.Equal(10, verdicts.Count(v => v == PacketVerdict.Accepted));
        Assert.All(verdicts[10..], v => Assert.Equal(PacketVerdict.GlobalLimit, v));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20000, Home));
    }

    [Fact]
    public void An_address_scanning_more_than_5_ports_is_ignored_for_24_hours_on_every_port()
    {
        var limits = Limits();
        var scanner = IPAddress.Parse("203.0.113.66");

        for (var p = 0; p < 5; p++) Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20000 + p, scanner));
        Assert.Equal(PacketVerdict.AddressBlocked, limits.TryPacket(20005, scanner));
        Assert.Equal(PacketVerdict.AddressBlocked, limits.TryPacket(20000, scanner));
        Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20000, Home));

        time.Advance(TimeSpan.FromHours(23));
        Assert.Equal(PacketVerdict.AddressBlocked, limits.TryPacket(20000, scanner));
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20000, scanner));
    }

    [Fact]
    public void Five_ports_of_the_same_station_in_an_hour_are_fine_and_old_ones_are_forgotten()
    {
        var limits = Limits();

        for (var round = 0; round < 3; round++)
        {
            for (var p = 0; p < 5; p++) Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(21000 + round * 5 + p, Home));
            time.Advance(TimeSpan.FromMinutes(61));
        }
    }

    [Fact]
    public void IPv6_addresses_of_the_same_64_count_as_one()
    {
        var limits = Limits();

        for (var p = 0; p < 5; p++) Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20000 + p, IPAddress.Parse($"2001:db8:1:2::{p + 1}")));

        Assert.Equal(PacketVerdict.AddressBlocked, limits.TryPacket(20005, IPAddress.Parse("2001:db8:1:2:ffff::9")));
        Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20005, IPAddress.Parse("2001:db8:1:3::1")));
    }

    [Fact]
    public void Past_the_tracked_addresses_new_ones_pass_without_being_tracked()
    {
        var limits = Limits(o => o.MaxTrackedAddresses = 1000);

        for (var i = 0; i < 1200; i++) limits.TryPacket(20000, IPAddress.Parse($"10.0.{i / 256}.{i % 256}"));

        Assert.Equal(1000, limits.TrackedAddresses);
        Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20001, IPAddress.Parse("10.9.9.9")));
    }

    [Fact]
    public void Addresses_not_seen_for_an_hour_are_forgotten()
    {
        var limits = Limits();
        for (var i = 0; i < 50; i++) limits.TryPacket(20000, IPAddress.Parse($"10.0.0.{i}"));

        time.Advance(TimeSpan.FromMinutes(61));
        limits.TryPacket(20000, Home);

        Assert.Equal(1, limits.TrackedAddresses);
    }

    [Fact]
    public void A_trusted_source_is_never_blocked_as_a_scanner_on_its_port_even_when_its_address_is()
    {
        var limits = Limits();
        limits.Trust(20000, Home);

        for (var p = 1; p <= 6; p++) limits.TryPacket(20000 + p, Home);

        Assert.Equal(PacketVerdict.AddressBlocked, limits.TryPacket(20007, Home));
        Assert.Equal(PacketVerdict.Accepted, limits.TryPacket(20000, Home));
    }

    [Fact]
    public void A_trusted_source_has_its_own_budget_ten_times_the_port_limit()
    {
        var limits = Limits(o => o.GlobalPacketsPerSecond = 100_000);
        limits.Trust(20001, Home);
        var spoofed = IPAddress.Parse("198.51.100.7");
        for (var i = 0; i < 700; i++) limits.TryPacket(20001, spoofed);

        var verdicts = Enumerable.Range(0, 6100).Select(_ => limits.TryPacket(20001, Home)).ToArray();

        Assert.Equal(6000, verdicts.Count(v => v == PacketVerdict.Accepted));
        Assert.Equal(PacketVerdict.PortFlood, limits.TryPacket(20001, spoofed));
    }

    [Fact]
    public void Trust_is_per_port_expires_after_a_day_and_is_capped()
    {
        var limits = Limits(o => o.MaxTrackedAddresses = 100);
        limits.Trust(20001, Home);
        for (var i = 0; i < 200; i++) limits.Trust(20002, IPAddress.Parse($"10.1.{i / 256}.{i % 256}"));
        Assert.Equal(100, limits.TrustedSources);

        var spoofed = IPAddress.Parse("198.51.100.7");
        for (var i = 0; i < 600; i++) limits.TryPacket(20003, spoofed);
        Assert.Equal(PacketVerdict.PortFlood, limits.TryPacket(20003, Home));

        time.Advance(TimeSpan.FromHours(24));
        limits.TryPacket(20004, Home);
        Assert.Equal(0, limits.TrustedSources);
    }

    [Fact]
    public void At_most_30_QSO_a_minute_on_a_port()
    {
        var limits = Limits();

        var verdicts = Enumerable.Range(0, 40).Select(_ => limits.TryQso(20001)).ToList();

        Assert.Equal(30, verdicts.Count(v => v == QsoVerdict.Accepted));
        Assert.All(verdicts.Skip(30), v => Assert.Equal(QsoVerdict.MinuteLimit, v));
        Assert.Equal(QsoVerdict.Accepted, limits.TryQso(20002));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(QsoVerdict.Accepted, limits.TryQso(20001));
    }

    // B437 (F5PBG, 14 and 15/12/2026): a whole log sent at 30 a minute stopped at 5000 a day, and the refusal looked
    // like the one of the minute. The day allows 20,000 now, and past it the refusal says it is the day's.
    [Fact]
    public void At_most_20000_QSO_a_UTC_day_on_a_port_refused_as_the_day_limit_then_again_after_midnight()
    {
        Assert.Equal(20_000, new IngestOptions().PortQsosPerDay);
        var limits = Limits();
        var taken = 0;
        var last = QsoVerdict.Accepted;
        for (var m = 0; m < 700; m++)
        {
            for (var q = 0; q < 30; q++)
            {
                last = limits.TryQso(20001);
                taken += last == QsoVerdict.Accepted ? 1 : 0;
            }
            time.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.Equal(20_000, taken);
        Assert.Equal(QsoVerdict.DayLimit, last);

        time.SetUtcNow(new DateTimeOffset(2026, 12, 10, 0, 0, 1, TimeSpan.Zero));
        Assert.Equal(QsoVerdict.Accepted, limits.TryQso(20001));
    }
}
