using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace HamQso.Spots.Infrastructure.Http;

/// <summary>
/// B532: one log line for every call that Supabase took and did not answer in time, with how many of that call since
/// the start. One for the whole server: the typed clients that use it are created more than once.
/// </summary>
public sealed partial class SupabaseTimeouts(ILogger<SupabaseTimeouts> logger)
{
    private readonly ConcurrentDictionary<string, int> counts = new(StringComparer.Ordinal);

    public void Add(string call, TimeSpan limit) =>
        LogTimeout(logger, call, limit.TotalSeconds, counts.AddOrUpdate(call, 1, (_, count) => count + 1));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Supabase {Call}: no answer in {Seconds} s (timeout number {Count} since the start)")]
    private static partial void LogTimeout(ILogger logger, string call, double seconds, int count);
}
