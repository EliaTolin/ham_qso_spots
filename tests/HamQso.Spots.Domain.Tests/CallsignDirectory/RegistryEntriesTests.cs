using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Domain.Tests.CallsignDirectory;

/// <summary>F154: every register's rows become rows of callsign_directory through the same rules.</summary>
public class RegistryEntriesTests
{
    private static readonly DateOnly Today = new(2026, 11, 21);

    [Fact]
    public void A_portable_or_foreign_form_is_kept_as_the_home_callsign_with_its_dxcc()
    {
        var row = RegistryEntries.Normalize(new RegistryEntry(" w6/k1abc/p "), Today)!;

        Assert.Equal("K1ABC", row.Callsign);
        Assert.Equal(291, row.Dxcc);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABCDEF")]
    [InlineData("12345")]
    [InlineData("K1 ABC")]
    public void What_is_not_a_callsign_is_dropped(string call) =>
        Assert.Null(RegistryEntries.Normalize(new RegistryEntry(call), Today));

    [Fact]
    public void A_licence_expired_before_today_is_dropped_one_expiring_today_is_kept()
    {
        Assert.Null(RegistryEntries.Normalize(new RegistryEntry("K1ABC") { ExpiresOn = Today.AddDays(-1) }, Today));
        Assert.NotNull(RegistryEntries.Normalize(new RegistryEntry("K1ABC") { ExpiresOn = Today }, Today));
        Assert.NotNull(RegistryEntries.Normalize(new RegistryEntry("K1ABC"), Today));
    }

    [Fact]
    public void Texts_are_trimmed_with_single_spaces_and_masked_or_empty_ones_are_missing()
    {
        var row = RegistryEntries.Normalize(new RegistryEntry("JA1ABC")
        {
            Name = "＊＊＊＊＊",
            FirstName = "  Mario   Luigi ",
            LastName = "",
            City = "*-*-*",
            Region = " 茨城県 ",
            Postcode = "   ",
            RegistryId = null,
        }, Today)!;

        Assert.Null(row.Name);
        Assert.Equal("Mario Luigi", row.FirstName);
        Assert.Null(row.LastName);
        Assert.Null(row.City);
        Assert.Equal("茨城県", row.Region);
        Assert.Null(row.Postcode);
        Assert.Null(row.RegistryId);
    }

    [Theory]
    [InlineData("jn45ab", "JN45AB")]
    [InlineData("JN45", "JN45")]
    [InlineData(" io86 ", "IO86")]
    [InlineData("JN45AZ", null)]
    [InlineData("ZZ45", null)]
    [InlineData("JN4", null)]
    [InlineData("JN45ABCD", null)]
    [InlineData(null, null)]
    public void Only_a_valid_4_or_6_character_locator_is_kept(string? given, string? kept) =>
        Assert.Equal(kept, RegistryEntries.Normalize(new RegistryEntry("IK2ABC") { Locator = given }, Today)!.Locator);

    [Fact]
    public void Extra_fields_are_kept_only_when_there_are_some()
    {
        Assert.Null(RegistryEntries.Normalize(new RegistryEntry("IK2ABC") { Extra = new Dictionary<string, string>() }, Today)!.Extra);
        var extra = new Dictionary<string, string> { ["class"] = "A" };
        Assert.Same(extra, RegistryEntries.Normalize(new RegistryEntry("IK2ABC") { Extra = extra }, Today)!.Extra);
    }

    [Fact]
    public void The_club_flag_passes_through()
    {
        Assert.True(RegistryEntries.Normalize(new RegistryEntry("W1AW") { IsClub = true }, Today)!.IsClub);
    }
}
