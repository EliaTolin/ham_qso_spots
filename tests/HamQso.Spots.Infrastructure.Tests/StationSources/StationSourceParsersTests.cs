using HamQso.Spots.Domain.StationSources;
using HamQso.Spots.Infrastructure.StationSources;

namespace HamQso.Spots.Infrastructure.Tests.StationSources;

/// <summary>F257: the four sources read from files recorded on 08/12/2026, plus a few broken rows added by hand.</summary>
public sealed class StationSourceParsersTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "stations", name);

    private static DateTimeOffset Unix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);

    [Fact]
    public void LoTW_keeps_good_rows_in_UTC_uppercase_the_latest_per_callsign_and_drops_broken_or_too_long_ones()
    {
        using var reader = File.OpenText(Fixture("lotw-user-activity.csv"));

        var users = LotwUserList.Parse(reader).ToDictionary(u => u.Callsign);

        Assert.Equal(["1A0C", "EA8/IU4VRB/P", "K1ABC"], users.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 15, 21, 3, TimeSpan.Zero), users["K1ABC"].LastUploadAt);
        Assert.Equal(TimeSpan.Zero, users["1A0C"].LastUploadAt.Offset);
    }

    [Fact]
    public void EQSL_AG_skips_the_heading_ignores_the_date_and_normalizes_the_callsigns()
    {
        using var reader = File.OpenText(Fixture("AGMemberListDated.txt"));

        var members = EqslAgList.Parse(reader);

        Assert.Equal(["1B/DF8AN", "1B/DL6NBR", "IU4VRB"], members.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EQSL_AG_without_its_heading_is_not_the_list()
    {
        using var reader = new StringReader("<html>maintenance</html>\nIU4VRB, 0000-00-00\n");
        Assert.Throws<InvalidDataException>(() => EqslAgList.Parse(reader));
    }

    [Fact]
    public void PSKReporter_reads_receivers_and_senders_drops_bad_locators_cuts_8_to_6_and_keeps_the_latest()
    {
        using var xml = File.OpenRead(Fixture("psk-query.xml"));

        var locators = PskReporterLocators.Parse(xml).ToDictionary(l => l.Callsign);

        Assert.Equal(["K8SRR", "VK2ACX", "W4ACM", "WB5KUO"], locators.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new PskLocator("W4ACM", "FM27CN", Unix(1796763653)), locators["W4ACM"]);
        Assert.Equal("PG99SH", locators["VK2ACX"].Locator);
        Assert.Equal(new PskLocator("WB5KUO", "EM12IM", Unix(1796763648)), locators["WB5KUO"]);
        Assert.Equal(new PskLocator("K8SRR", "FM09UI", Unix(1796763600)), locators["K8SRR"]);
    }

    [Fact]
    public void POTA_reads_name_QTH_last_upload_and_counts()
    {
        var now = new DateTimeOffset(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);

        var profile = PotaUserJson.Parse(File.ReadAllText(Fixture("pota-user.json")), "K4SWL", now);

        Assert.Equal(new PotaProfile("K4SWL", true, now)
        {
            Name = "Thomas Witherspoon",
            Qth = "Swannanoa, NC, USA",
            LastUploadAt = new DateTimeOffset(2026, 12, 8, 11, 33, 4, TimeSpan.Zero),
            Activations = 657,
            Parks = 165,
            HunterParks = 1611,
        }, profile);
    }

    [Fact]
    public void POTA_with_empty_fields_keeps_them_null()
    {
        var now = new DateTimeOffset(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);

        var profile = PotaUserJson.Parse("""{"callsign":"K1ABC","name":" ","qth":null,"last_upload":null}""", "K1ABC", now);

        Assert.Equal(new PotaProfile("K1ABC", true, now), profile);
    }
}
