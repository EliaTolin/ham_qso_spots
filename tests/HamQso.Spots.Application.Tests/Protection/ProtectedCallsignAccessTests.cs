using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Protection;

namespace HamQso.Spots.Application.Tests.Protection;

public class ProtectedCallsignAccessTests
{
    private static readonly TokenUser Owner = new("owner", false, false);

    private static async Task<CallsignAccess> Ask(TokenUser user, string callsign, IProfileReader? profiles = null)
    {
        var registry = new ProtectedCallsignRegistry(new FakeCallsignSource("IN3FOB"), new RecordingHealth());
        await registry.RefreshAsync(TestContext.Current.CancellationToken);
        return await new ProtectedCallsignAccess(profiles ?? new Profiles(), registry).OfAsync(user, callsign, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("IN3FOB")]
    [InlineData("IN3FOB/P")]
    [InlineData("EA8/IN3FOB")]
    public async Task A_protected_callsign_is_for_the_account_that_protects_it_only(string callsign)
    {
        Assert.Equal(CallsignAccess.Allowed, await Ask(Owner, callsign));
        Assert.Equal(CallsignAccess.Protected, await Ask(new TokenUser("other", false, false), callsign));
        Assert.Equal(CallsignAccess.Protected, await Ask(new TokenUser("nobody", false, false), callsign));
    }

    [Fact]
    public async Task An_anonymous_user_never_sees_a_protected_callsign_whatever_their_profile_says() =>
        Assert.Equal(CallsignAccess.Protected, await Ask(Owner with { IsAnonymous = true }, "IN3FOB"));

    [Fact]
    public async Task Any_other_callsign_is_open_to_everyone_without_reading_the_profile()
    {
        Assert.Equal(CallsignAccess.Allowed, await Ask(new TokenUser("x", false, true), "K1ABC", new Broken()));
        Assert.Equal(CallsignAccess.Allowed, await new ProtectedCallsignAccess(new Broken()).OfAsync(Owner, "IN3FOB", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task When_the_profile_cannot_be_read_it_is_neither_a_yes_nor_a_no() =>
        Assert.Equal(CallsignAccess.Unknown, await Ask(Owner, "IN3FOB", new Broken()));

    private sealed class Profiles : IProfileReader
    {
        public Task<string?> CallsignAsync(string userId, CancellationToken cancellationToken) =>
            Task.FromResult(userId switch { "owner" => "in3fob", "other" => "K1ABC", _ => null });
    }

    private sealed class Broken : IProfileReader
    {
        public Task<string?> CallsignAsync(string userId, CancellationToken cancellationToken) => throw new HttpRequestException("supabase down");
    }
}
