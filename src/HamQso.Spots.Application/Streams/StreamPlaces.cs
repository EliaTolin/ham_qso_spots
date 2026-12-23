namespace HamQso.Spots.Application.Streams;

/// <summary>A stream let in (<see cref="Lease"/>, dispose it at the end), or the error code and how long to wait.</summary>
public sealed record StreamAdmission(IDisposable? Lease, string? Error, TimeSpan? RetryAfter);

/// <summary>
/// The places of one kind of live stream (the RBN of the coverage test, PSK Reporter): how many can be open at
/// once per user, per address of anonymous users and for all the anonymous users of the server. In memory: a
/// restart resets the counts.
/// </summary>
public sealed class StreamPlaces
{
    public const int MaxPerUser = 2;

    /// <summary>Anonymous users of one client address (<see cref="Proxy.AddressKey"/>): a new anonymous user per stream gets no more.</summary>
    public const int MaxAnonymousPerAddress = 4;

    /// <summary>All the anonymous streams together; accounts are not counted in it.</summary>
    public const int MaxAnonymous = 300;

    /// <summary>What a refused client is told to wait (Retry-After).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, int> users = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> addresses = new(StringComparer.Ordinal);
    private int anonymous;
    private readonly Lock gate = new();

    /// <summary>
    /// A place for one more stream (dispose its lease at the end), or why not:
    /// "too_many_streams" (2 per user; for anonymous users also 4 per client
    /// address) or "busy" (300 anonymous streams on the server).
    /// </summary>
    public StreamAdmission TryStart(string userId, bool isAnonymous, string address)
    {
        lock (gate)
        {
            if (users.GetValueOrDefault(userId) >= MaxPerUser) return new(null, "too_many_streams", RetryAfter);
            if (isAnonymous && addresses.GetValueOrDefault(address) >= MaxAnonymousPerAddress) return new(null, "too_many_streams", RetryAfter);
            if (isAnonymous && anonymous >= MaxAnonymous) return new(null, "busy", RetryAfter);
            users[userId] = users.GetValueOrDefault(userId) + 1;
            if (isAnonymous)
            {
                addresses[address] = addresses.GetValueOrDefault(address) + 1;
                anonymous++;
            }
        }
        return new(new Lease(this, userId, isAnonymous ? address : null), null, null);
    }

    private void End(string userId, string? anonymousAddress)
    {
        lock (gate)
        {
            Release(users, userId);
            if (anonymousAddress is null) return;
            Release(addresses, anonymousAddress);
            anonymous--;
        }
    }

    private static void Release(Dictionary<string, int> counts, string key)
    {
        if (counts.GetValueOrDefault(key) <= 1) counts.Remove(key);
        else counts[key]--;
    }

    private sealed class Lease(StreamPlaces owner, string userId, string? anonymousAddress) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) owner.End(userId, anonymousAddress);
        }
    }
}
