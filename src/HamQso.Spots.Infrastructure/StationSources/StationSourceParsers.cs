using System.Globalization;
using System.Text.Json;
using System.Xml;
using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Infrastructure.StationSources;

/// <summary>F257: lotw-user-activity.csv ("CALL,yyyy-MM-dd,HH:mm:ss", UTC): the latest upload per callsign, broken rows skipped.</summary>
public static class LotwUserList
{
    public static IReadOnlyList<LotwUser> Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var users = new Dictionary<string, LotwUser>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split(',');
            if (parts.Length < 3) continue;
            var callsign = StationCallsign.Normalize(parts[0]);
            if (callsign is null || !DateTime.TryParseExact(
                    $"{parts[1].Trim()} {parts[2].Trim()}",
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var at))
            {
                continue;
            }
            var user = new LotwUser(callsign, new DateTimeOffset(at, TimeSpan.Zero));
            if (!users.TryGetValue(callsign, out var known) || known.LastUploadAt < user.LastUploadAt) users[callsign] = user;
        }
        return [.. users.Values];
    }
}

/// <summary>F257: AGMemberListDated.txt: a heading, then "CALL, date" per line; the date is not used.</summary>
public static class EqslAgList
{
    public const string Heading = "List of AG members";

    public static IReadOnlyList<string> Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.ReadLine() is not { } first || !first.StartsWith(Heading, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Not the eQSL AG member list");
        }
        var members = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (StationCallsign.Normalize(line.Split(',')[0]) is { } callsign) members.Add(callsign);
        }
        return [.. members];
    }
}

/// <summary>
/// F257: PSKReporter's query XML: the locator of each active receiver (seen at the answer's <c>currentSeconds</c>) and
/// of each sender (at its <c>flowStartSeconds</c>); the latest per callsign.
/// </summary>
public static class PskReporterLocators
{
    public static IReadOnlyList<PskLocator> Parse(Stream xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var latest = new Dictionary<string, PskLocator>(StringComparer.Ordinal);
        var now = DateTimeOffset.MinValue;
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true });
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            switch (reader.LocalName)
            {
                case "receptionReports":
                    now = Seconds(reader.GetAttribute("currentSeconds")) ?? now;
                    break;
                case "activeReceiver":
                    Keep(latest, reader.GetAttribute("callsign"), reader.GetAttribute("locator"), now);
                    break;
                case "receptionReport":
                    if (Seconds(reader.GetAttribute("flowStartSeconds")) is { } at)
                    {
                        Keep(latest, reader.GetAttribute("senderCallsign"), reader.GetAttribute("senderLocator"), at);
                    }
                    break;
            }
        }
        return [.. latest.Values];
    }

    private static void Keep(Dictionary<string, PskLocator> latest, string? rawCallsign, string? rawLocator, DateTimeOffset at)
    {
        if (at == DateTimeOffset.MinValue) return;
        var callsign = StationCallsign.Normalize(rawCallsign);
        var locator = StationLocator.Normalize(rawLocator);
        if (callsign is null || locator is null) return;
        if (!latest.TryGetValue(callsign, out var known) || known.SeenAt <= at) latest[callsign] = new PskLocator(callsign, locator, at);
    }

    private static DateTimeOffset? Seconds(string? raw) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(seconds))
            : null;
}

/// <summary>F257: api.pota.app/stats/user/CALL: name, QTH, last upload (UTC without zone) and the counts.</summary>
public static class PotaUserJson
{
    public static PotaProfile Parse(string json, string callsign, DateTimeOffset now)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new PotaProfile(callsign, true, now)
        {
            Name = Text(root, "name"),
            Qth = Text(root, "qth"),
            LastUploadAt = DateTime.TryParse(
                Text(root, "last_upload"),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var at) ? new DateTimeOffset(at, TimeSpan.Zero) : null,
            Activations = Count(root, "activator", "activations"),
            Parks = Count(root, "activator", "parks"),
            HunterParks = Count(root, "hunter", "parks"),
        };
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    private static int? Count(JsonElement root, string group, string name) =>
        root.TryGetProperty(group, out var g) && g.ValueKind == JsonValueKind.Object
        && g.TryGetProperty(name, out var value) && value.TryGetInt32(out var count)
            ? count
            : null;
}
