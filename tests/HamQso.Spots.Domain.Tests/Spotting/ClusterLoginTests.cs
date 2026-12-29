using System.Text.Json;
using HamQso.Spots.Domain.Spotting;

namespace HamQso.Spots.Domain.Tests.Spotting;

public class ClusterLoginTests
{
    [Theory]
    [InlineData("IU4VRB", 7, "IU4VRB-7")]
    [InlineData(" iu4vrb ", 1, "IU4VRB-1")]
    [InlineData("IU4VRB/P", 99, "IU4VRB/P-99")]
    public void The_login_is_the_profile_callsign_with_the_SSID(string callsign, int ssid, string login) =>
        Assert.Equal(login, ClusterLogin.Create(callsign, ssid));

    [Theory]
    [InlineData(1, true)]
    [InlineData(99, true)]
    [InlineData(0, false)]
    [InlineData(100, false)]
    [InlineData(-7, false)]
    [InlineData(null, false)]
    public void The_SSID_goes_from_1_to_99(int? ssid, bool valid) => Assert.Equal(valid, ClusterLogin.IsValidSsid(ssid));

    /// <summary>
    /// Copy of ham_qso_supabase/supabase/functions/_shared/profile_callsign_cases.json, the cases of
    /// public.callsign_valid (the check on public.profiles.callsign): keep identical.
    /// </summary>
    public static TheoryData<string, bool, string> ProfileCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "profile_callsign_cases.json")));
        var data = new TheoryData<string, bool, string>();
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            data.Add(c.GetProperty("input").GetString()!, c.GetProperty("valid").GetBoolean(), c.GetProperty("note").GetString()!);
        }
        return data;
    }

    // F285 (answer 1 of Elia): the login accepts exactly the callsigns a profile accepts, no other rule.
    [Theory]
    [MemberData(nameof(ProfileCases))]
    public void A_login_callsign_follows_the_rule_of_the_profiles(string callsign, bool valid, string note) =>
        Assert.True(ClusterLogin.IsProfileCallsign(callsign) == valid, $"{callsign}: {note}");

    [Theory]
    [InlineData(" iu4vrb ", "IU4VRB")]
    // Trimmed, as the database trigger does: the newline never reaches the login.
    [InlineData("IU4VRB\n", "IU4VRB")]
    [InlineData("ABCDEFGHI", "ABCDEFGHI")]
    [InlineData(null, null)]
    [InlineData("IU4VRB-7", null)]
    [InlineData("IU4VRB\r\nSET/PASSWORD", null)]
    [InlineData("IU4VRB/QRPPP", null)]
    public void The_login_callsign_is_trimmed_and_uppercase_before_the_check(string? callsign, string? normalized) =>
        Assert.Equal(normalized, ClusterLogin.NormalizeCallsign(callsign));

    [Fact]
    public void A_login_is_never_made_with_a_wrong_SSID_or_callsign()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ClusterLogin.Create("IU4VRB", 0));
        Assert.Throws<ArgumentException>(() => ClusterLogin.Create(" ", 7));
        Assert.Throws<ArgumentException>(() => ClusterLogin.Create("IU4VRB\r\nBYE", 7));
    }
}
