using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Domain.Tests.StationSources;

/// <summary>F257: what /v1/stations answers from the rows of the full and the base callsign.</summary>
public sealed class StationLookupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);

    private static StationRows Rows(
        IEnumerable<LotwUser>? lotw = null,
        IEnumerable<string>? eqsl = null,
        IEnumerable<PskLocator>? psk = null,
        IEnumerable<PotaProfile>? pota = null) => new(
            (lotw ?? []).ToDictionary(l => l.Callsign),
            (eqsl ?? []).ToHashSet(),
            (psk ?? []).ToDictionary(p => p.Callsign),
            (pota ?? []).ToDictionary(p => p.Callsign));

    [Fact]
    public void The_keys_are_the_full_and_the_base_callsign()
    {
        Assert.Equal(["EA8/IU4VRB/P", "IU4VRB"], StationLookup.Keys("EA8/IU4VRB/P"));
        Assert.Equal(["IU4VRB"], StationLookup.Keys("IU4VRB"));
    }

    [Fact]
    public void LoTW_eQSL_and_POTA_come_from_the_full_callsign_first_then_the_base()
    {
        var full = new LotwUser("EA8/IU4VRB/P", Now.AddDays(-1));
        var home = new LotwUser("IU4VRB", Now.AddDays(-3));
        var rows = Rows(
            lotw: [full, home],
            eqsl: ["IU4VRB"],
            pota: [new PotaProfile("IU4VRB", true, Now) { Name = "Elia", Activations = 3 }]);

        var data = StationLookup.Pick("EA8/IU4VRB/P", rows, Now);

        Assert.Equal(full, data.Lotw);
        Assert.True(data.EqslAg);
        Assert.Equal("Elia", data.Pota?.Name);
        Assert.Equal(home, StationLookup.Pick("EA8/IU4VRB/P", Rows(lotw: [home]), Now).Lotw);
    }

    [Fact]
    public void PSKReporter_only_on_the_full_callsign_and_only_seen_in_the_last_30_days()
    {
        var home = new PskLocator("IU4VRB", "JN54QI", Now.AddHours(-1));
        Assert.Null(StationLookup.Pick("IU4VRB/P", Rows(psk: [home]), Now).Psk);
        Assert.Equal(home, StationLookup.Pick("IU4VRB", Rows(psk: [home]), Now).Psk);
        var old = home with { SeenAt = Now.AddDays(-30).AddMinutes(-1) };
        Assert.Null(StationLookup.Pick("IU4VRB", Rows(psk: [old]), Now).Psk);
    }

    [Fact]
    public void A_not_found_POTA_profile_is_no_profile()
    {
        var rows = Rows(pota: [new PotaProfile("IU4VRB", false, Now)]);
        Assert.Null(StationLookup.Pick("IU4VRB", rows, Now).Pota);
    }

    [Fact]
    public void An_unknown_callsign_has_nothing()
    {
        var data = StationLookup.Pick("K1ABC", Rows(), Now);
        Assert.Equal(new StationData("K1ABC", null, false, null, null), data);
    }

    [Fact]
    public void POTA_is_asked_for_the_base_callsign_when_its_profile_is_missing_or_old()
    {
        Assert.Equal("IU4VRB", StationLookup.PotaToAsk("EA8/IU4VRB/P", Rows(), Now));
        Assert.Null(StationLookup.PotaToAsk("IU4VRB/P", Rows(pota: [new PotaProfile("IU4VRB", true, Now.AddDays(-1))]), Now));
        Assert.Equal("IU4VRB", StationLookup.PotaToAsk("IU4VRB", Rows(pota: [new PotaProfile("IU4VRB", true, Now.AddDays(-8))]), Now));
    }
}
