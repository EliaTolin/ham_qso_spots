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

    [Fact]
    public async Task While_the_protected_callsigns_were_never_read_it_cannot_be_told_for_anyone()
    {
        var source = new Sometimes { Failure = new HttpRequestException("supabase down") };
        var registry = new ProtectedCallsignRegistry(source, new RecordingHealth());
        var access = new ProtectedCallsignAccess(new Profiles(), registry);
        await registry.RefreshAsync(Ct);
        Assert.Equal(CallsignAccess.Unknown, await access.OfAsync(Owner, "IN3FOB", Ct));
        Assert.Equal(CallsignAccess.Unknown, await access.OfAsync(Owner with { IsAnonymous = true }, "K1ABC", Ct));

        source.Failure = null;
        await registry.RefreshAsync(Ct);
        Assert.Equal(CallsignAccess.Allowed, await access.OfAsync(Owner, "K1ABC", Ct));

        source.Failure = new HttpRequestException("supabase down");
        await registry.RefreshAsync(Ct);
        Assert.Equal(CallsignAccess.Allowed, await access.OfAsync(Owner, "K1ABC", Ct));
    }

    [Fact]
    public async Task Who_is_looking_is_refused_when_the_callsign_becomes_protected_by_someone_else()
    {
        var source = new Sometimes();
        var registry = new ProtectedCallsignRegistry(source, new RecordingHealth());
        var access = new ProtectedCallsignAccess(new Profiles(), registry);
        await registry.RefreshAsync(Ct);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var other = access.WaitUntilRefusedAsync(new TokenUser("other", false, false), "IN3FOB/P", end.Token);
        var owner = access.WaitUntilRefusedAsync(Owner, "IN3FOB", end.Token);

        source.Callsigns = ["DL1XYZ"];
        await registry.RefreshAsync(Ct);
        await Task.Delay(50, Ct);
        Assert.False(other.IsCompleted);

        source.Callsigns = ["DL1XYZ", "IN3FOB"];
        await registry.RefreshAsync(Ct);
        await other.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(50, Ct);
        Assert.False(owner.IsCompleted);
        await end.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Sometimes : IProtectedCallsignSource
    {
        public IReadOnlyList<string> Callsigns { get; set; } = [];

        public Exception? Failure { get; set; }

        public Task<IReadOnlyList<string>> LoadAsync(CancellationToken cancellationToken) =>
            Failure is null ? Task.FromResult(Callsigns) : Task.FromException<IReadOnlyList<string>>(Failure);
    }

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
