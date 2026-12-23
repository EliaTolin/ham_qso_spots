using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Infrastructure.Protection;
using Microsoft.Extensions.Options;

namespace HamQso.Spots.Infrastructure.PskReporter;

/// <summary>The health of the "pskreporter" signal of the protection (/health "protection_pskreporter").</summary>
public sealed class PskReporterProbe(PskReporterFeed feed, IOptions<ProtectionOptions> options) : IProtectionProbe
{
    public ProtectionSignal Signal => ProtectionSignal.PskReporter;

    public string? Problem() => feed.IsConnected ? CapProblem() : $"not connected to {feed.Host}: {feed.LastError ?? "starting"}";

    /// <summary>The cap is a standing condition: said once an hour, not at every batch.</summary>
    public TimeSpan? ReportEvery => feed.IsConnected && CapProblem() is not null ? TimeSpan.FromHours(1) : null;

    /// <summary>"cap exceeded: N &gt; M" when the callsigns to listen to, protected or open in the app, are more than the cap, else null.</summary>
    public string? CapProblem()
    {
        var (asked, cap) = (feed.AskedCallsigns(), options.Value.PskReporterMaxCallsigns);
        return asked > cap ? $"cap exceeded: {asked} > {cap}" : null;
    }
}
