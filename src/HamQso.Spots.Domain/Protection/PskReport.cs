using System.Text.Json;
using HamQso.Spots.Domain.Radio;

namespace HamQso.Spots.Domain.Protection;

/// <summary>
/// A PSKReporter report (MQTT feed v2): <see cref="Sender"/> was heard by <see cref="Receiver"/>.
/// <see cref="HeardAt"/>: when, said by the receiver (the reports come minutes later); null when it does not say.
/// </summary>
public sealed record PskReport(
    string Sender, string Receiver, string? ReceiverLocator, string Band, double FrequencyKhz, string? Mode, int? SnrDb, DateTimeOffset? HeardAt = null);

public static class PskReportParser
{
    /// <summary>The end of the year 9999, in Unix seconds: the last one a date can hold.</summary>
    private const long MaxUnixSeconds = 253402300799;

    /// <summary>The report of a message payload (keys sc, rc, rl, f in Hz, md, rp, b, t in Unix seconds), or null when it is not a usable report.</summary>
    public static PskReport? Parse(ReadOnlySpan<byte> payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var sender = Text(root, "sc");
            var receiver = Text(root, "rc");
            if (sender is null || receiver is null || Number(root, "f") is not { } f || !f.TryGetDouble(out var hz)) return null;
            var khz = hz / 1000;
            var band = Text(root, "b") is { } b && Bands.Labels.Contains(b) ? b : Bands.Of(khz);
            if (band is null) return null;
            return new PskReport(
                sender.ToUpperInvariant(),
                receiver.ToUpperInvariant(),
                Text(root, "rl"),
                band,
                khz,
                Text(root, "md"),
                Number(root, "rp") is { } rp && rp.TryGetInt32(out var snr) ? snr : null,
                Number(root, "t") is { } t && t.TryGetInt64(out var seconds) && seconds is > 0 and <= MaxUnixSeconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Number(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v : null;

    private static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}

/// <summary>
/// The MQTT topics to listen to: only the callsigns asked (protected, F107, or open in the app, F346), never the whole feed. Topic:
/// <c>pskr/filter/v2/{band}/{mode}/{sender}/{receiver}/...</c>. The feed writes a "/" of a callsign as "."
/// (DL7EDU/P is "DL7EDU.P"; community-observed, the feed documents no rule), the payload keeps the "/".
/// Limitation, by design: an MQTT wildcard is a whole topic level, so a sender with a prefix ("DL/IN3FOB",
/// "DL.IN3FOB" in the topic) cannot be matched without listening to every sender; those are missed. Suffixes
/// are covered by <see cref="SuffixVariants"/>; any other suffix too.
/// </summary>
public static class PskTopics
{
    /// <summary>The portable suffixes a topic segment can carry, with the "." the feed puts for the "/".</summary>
    public static readonly string[] SuffixVariants = [".P", ".M", ".QRP", ".MM", ".A"];

    /// <summary>For every callsign: the sender as it is, and with each suffix of <see cref="SuffixVariants"/>.</summary>
    public static IReadOnlyList<string> For(IEnumerable<string> baseCallsigns)
    {
        ArgumentNullException.ThrowIfNull(baseCallsigns);
        return [.. baseCallsigns.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .SelectMany(c => new[] { c }.Concat(SuffixVariants.Select(s => c + s)))
            .Select(sender => $"pskr/filter/v2/+/+/{sender}/#")];
    }
}
