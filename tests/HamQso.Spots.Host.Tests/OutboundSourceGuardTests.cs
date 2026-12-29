using System.Text.RegularExpressions;

namespace HamQso.Spots.Host.Tests;

/// <summary>
/// B361, guard on the source: a new client or a new header cannot send HamQSO or us to an outside service without
/// a test going red. <see cref="FeedClientsTests"/> checks the clients that exist; this checks the code that could add
/// one.
/// </summary>
public sealed partial class OutboundSourceGuardTests
{
    /// <summary>The only files allowed to set identifying headers: SOTA (asked for them), the feed factory that applies
    /// SOTA's, the MIC register (generic browser one) and the proxy (forwards the user's own headers).</summary>
    private static readonly string[] AllowedHeaderFiles =
    [
        "SotaFeed.cs", "SpotSourceFactory.cs", "OutboundHttp.cs", "MicRegistryProvider.cs", "UpstreamProxy.cs",
    ];

    /// <summary>Clients that only call our own Supabase, and the Uptime Kuma push of the UDP ingest (F261). The proxy is
    /// outbound too (B369: no traceparent).</summary>
    private static readonly string[] InternalClients = ["Supabase", "HousekeepingWorker.PushClient"];

    [GeneratedRegex(@"""User-Agent""|\.UserAgent\.|Headers\.From\b|Referrer|IU4VRB|hamqso\.app|appcontact", RegexOptions.IgnoreCase)]
    private static partial Regex Identifying();

    [GeneratedRegex(@"AddHttpClient(?:<[^>]*>)?\([^;]*;", RegexOptions.Singleline)]
    private static partial Regex Registration();

    [Fact]
    public void Only_the_allowed_files_put_an_identifying_header_or_our_name_in_the_code()
    {
        var offenders = SourceFiles()
            .Where(f => !AllowedHeaderFiles.Contains(Path.GetFileName(f)))
            .SelectMany(f => File.ReadLines(f)
                .Select((line, i) => (line, i))
                .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Identifying().IsMatch(x.line))
                .Select(x => $"{Path.GetFileName(f)}:{x.i + 1}: {x.line.Trim()}"))
            .ToList();

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Every_client_that_calls_outside_is_registered_as_outbound()
    {
        var registrations = SourceFiles()
            .SelectMany(f => Registration().Matches(File.ReadAllText(f)).Select(m => m.Value))
            .ToList();

        Assert.NotEmpty(registrations);
        var bare = registrations
            .Where(r => !r.Contains(".AsOutbound(", StringComparison.Ordinal))
            .Where(r => !InternalClients.Any(name => r.Contains(name, StringComparison.Ordinal)))
            .ToList();
        Assert.True(bare.Count == 0, string.Join(Environment.NewLine, bare));
    }

    private static IEnumerable<string> SourceFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HamQso.Spots.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Directory.EnumerateFiles(Path.Combine(dir.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }
}
