using System.Text.Json;
using HamQso.Spots.Application.Ports;
using Microsoft.AspNetCore.Http.Features;

namespace HamQso.Spots.Host;

/// <summary>How long a live stream lasts at most, and how often a quiet one gets a comment (proxies close silent ones).</summary>
public readonly record struct SseTimes(TimeSpan Heartbeat, TimeSpan MaxDuration);

/// <summary>
/// A live Server-Sent Events answer (GET /v1/rbn, GET /v1/psk): ": connected", one event per item, ": ping" when
/// quiet, "event: status" when the feed behind it is not up or changes, "event: end" at the time limit.
/// </summary>
public static class SseWriter
{
    public const string Opened = ": connected\n\n";
    public const string Ping = ": ping\n\n";
    public const string TimeLimit = "event: end\ndata: time_limit\n\n";

    /// <summary>One event without a type: one line of data, whatever is in <paramref name="line"/>.</summary>
    public static string Event(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return $"data: {line.ReplaceLineEndings(" ")}\n\n";
    }

    /// <summary>One event of type <paramref name="type"/> with one line of JSON.</summary>
    public static string Event(string type, string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return $"event: {type}\n{Event(json)}";
    }

    /// <summary>The "event: status" of a feed.</summary>
    public static string Status(RbnFeedState state) => Event("status", JsonSerializer.Serialize(new { feed = State(state) }));

    public static string State(RbnFeedState state) => state switch
    {
        RbnFeedState.Up => "up",
        RbnFeedState.Reconnecting => "reconnecting",
        _ => "down",
    };

    /// <summary>
    /// Writes the items of <paramref name="open"/> until the client leaves ("closed") or the time is over
    /// ("time_limit"); says how many. <paramref name="feed"/>: whose state is told (null: never).
    /// <paramref name="first"/>: an event that comes before everything else, state included.
    /// </summary>
    public static async Task<(int Count, string Reason)> WriteAsync<T>(
        HttpContext http,
        Func<CancellationToken, IAsyncEnumerable<T>> open,
        Func<T, string> format,
        IFeedState? feed,
        SseTimes times,
        TimeProvider time,
        string? first = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(format);
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        using var limit = new CancellationTokenSource(times.MaxDuration, time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, limit.Token);
        var count = 0;
        var said = RbnFeedState.Up;
        var items = open(stop.Token).GetAsyncEnumerator(stop.Token);
        Task<bool>? next = null;
        try
        {
            await SendAsync(http, Opened + first);
            next = items.MoveNextAsync().AsTask();
            while (true)
            {
                using var beat = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                var ping = Task.Delay(times.Heartbeat, time, beat.Token);
                var waits = new List<Task> { next, ping };
                // Waited for before it is read, so a change in between is not missed.
                if (feed is not null) waits.Add(feed.WaitForChangeAsync(beat.Token));
                // The feed's state, said when it is not what the client was last told (up at the start).
                if (feed?.Status.State is { } state && state != said)
                {
                    said = state;
                    await SendAsync(http, Status(said));
                }
                var done = await Task.WhenAny(waits);
                await beat.CancelAsync();
                if (done == next)
                {
                    if (!await next) break;
                    await SendAsync(http, format(items.Current));
                    count++;
                    next = items.MoveNextAsync().AsTask();
                }
                else if (stop.IsCancellationRequested)
                {
                    break;
                }
                else if (done == ping)
                {
                    await SendAsync(http, Ping);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // The client went away while being written to.
        }
        finally
        {
            await stop.CancelAsync();
            if (next is not null)
            {
                try
                {
                    await next;
                }
                catch (OperationCanceledException)
                {
                }
            }
            await items.DisposeAsync();
        }

        if (!limit.IsCancellationRequested || http.RequestAborted.IsCancellationRequested) return (count, "closed");
        try
        {
            await SendAsync(http, TimeLimit);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
        return (count, "time_limit");
    }

    private static async Task SendAsync(HttpContext http, string text)
    {
        await http.Response.WriteAsync(text, http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
    }
}
