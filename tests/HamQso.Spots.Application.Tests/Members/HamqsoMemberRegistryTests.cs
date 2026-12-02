using HamQso.Spots.Application.Members;
using HamQso.Spots.Application.Ports;

namespace HamQso.Spots.Application.Tests.Members;

/// <summary>F172: the HamQSO members are read again at intervals; a failed read keeps the last list and says so.</summary>
public sealed class HamqsoMemberRegistryTests
{
    [Fact]
    public async Task Empty_until_read_then_the_list_and_a_failure_keeps_it_and_is_reported()
    {
        var health = new Health();
        var source = new Source { Calls = ["IU4FAB"] };
        var registry = new HamqsoMemberRegistry(source, health);
        Assert.Null(registry.Current);

        await registry.RefreshAsync(CancellationToken.None);
        Assert.True(registry.Current!.Uses("IU4FAB"));

        source.Fail = true;
        await registry.RefreshAsync(CancellationToken.None);
        Assert.True(registry.Current!.Uses("IU4FAB"));

        Assert.Equal([(HamqsoMemberRegistry.HealthName, true), (HamqsoMemberRegistry.HealthName, false)], health.Calls);
    }

    private sealed class Source : IHamqsoMemberSource
    {
        public string[] Calls { get; set; } = [];

        public bool Fail { get; set; }

        public Task<IReadOnlyList<string>> LoadAsync(CancellationToken cancellationToken) =>
            Fail ? throw new HttpRequestException("down") : Task.FromResult<IReadOnlyList<string>>(Calls);
    }

    private sealed class Health : ISourceHealth
    {
        public List<(string, bool)> Calls { get; } = [];

        public void Succeeded(string source) => Calls.Add((source, true));

        public void Failed(string source, string reason) => Calls.Add((source, false));
    }
}
