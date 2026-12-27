using System.Globalization;
using System.Text.RegularExpressions;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Primitives;

namespace HamQso.Spots.Host;

/// <summary>The query of GET /v1/spots, checked; a string says what is wrong.</summary>
public sealed record SpotQuery(SpotFilter Filter, int? Limit, long? SinceSeq);

/// <summary>F247: the one thing GET /v1/spots/search looks for, checked.</summary>
public abstract record SpotSearchQuery
{
    public sealed record ByCall(string Call) : SpotSearchQuery;

    public sealed record OnFrequency(double Khz) : SpotSearchQuery;

    public sealed record OfReference(string Reference) : SpotSearchQuery;
}

public static partial class SpotQueryParser
{
    private static readonly Dictionary<string, SpotProgram> Programs = new(StringComparer.Ordinal)
    {
        ["dx"] = SpotProgram.Dx,
        ["pota"] = SpotProgram.Pota,
        ["sota"] = SpotProgram.Sota,
        ["wwff"] = SpotProgram.Wwff,
        ["rbn"] = SpotProgram.Rbn,
    };

    private static readonly HashSet<string> BandValues = [.. Bands.Labels, SpotTopics.Other];

    private static readonly HashSet<string> ModeValues = ["cw", "phone", "digital", SpotTopics.Other];

    private static readonly HashSet<string> DxContinents = ["AF", "AN", "AS", "EU", "NA", "OC", "SA"];

    /// <summary>program (required), band and mode (repeatable, the topic segments), the filters of the DX list (B633), limit, since_seq.</summary>
    public static SpotQuery? Parse(Func<string, StringValues> query, out string? error)
    {
        ArgumentNullException.ThrowIfNull(query);
        error = null;
        if (!Programs.TryGetValue(query("program").ToString(), out var program))
        {
            error = "program must be dx, pota, sota, wwff or rbn";
            return null;
        }
        var bands = Values(query("band"));
        if (bands.FirstOrDefault(b => !BandValues.Contains(b)) is { } badBand)
        {
            error = $"unknown band '{badBand}'";
            return null;
        }
        var modes = Values(query("mode"));
        if (modes.FirstOrDefault(m => !ModeValues.Contains(m)) is { } badMode)
        {
            error = $"mode must be cw, phone, digital or other, not '{badMode}'";
            return null;
        }
        int? limit = null;
        if (query("limit").ToString() is { Length: > 0 } l)
        {
            if (!int.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                error = "limit must be a positive number";
                return null;
            }
            limit = n;
        }
        long? since = null;
        if (query("since_seq").ToString() is { Length: > 0 } s)
        {
            if (!long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                error = "since_seq must be a seq received before";
                return null;
            }
            since = n;
        }
        var continent = NullIfEmpty(query("dx_continent"));
        if (continent is not null && !DxContinents.Contains(continent))
        {
            error = $"unknown dx_continent '{continent}'";
            return null;
        }
        if (Entities(query("dxcc")) is not { } dxcc || Entities(query("dxcc_not")) is not { } excluded)
        {
            error = "dxcc and dxcc_not must be DXCC entity numbers";
            return null;
        }
        var heardFrom = NullIfEmpty(query("heard_from"));
        if (heardFrom is not null && !Area().IsMatch(heardFrom))
        {
            error = "heard_from must be a continent (EU), a CQ zone (Z15) or a DXCC entity (D248)";
            return null;
        }
        var wpm = Speed(NullIfEmpty(query("wpm")), out var badSpeed);
        if (badSpeed)
        {
            error = "wpm must be a range (15-25) or a lowest speed (40-)";
            return null;
        }
        var filter = new SpotFilter(program, bands, modes)
        {
            DxContinent = continent,
            Dxcc = dxcc,
            DxccExcluded = excluded,
            HeardFrom = heardFrom,
            Wpm = wpm,
        };
        return new SpotQuery(filter, limit, since);
    }

    /// <summary>The khz of GET /v1/spots/on-frequency: a plain positive number, null with a message otherwise.</summary>
    public static double? ParseFrequency(Func<string, StringValues> query, out string? error)
    {
        ArgumentNullException.ThrowIfNull(query);
        error = null;
        if (double.TryParse(query("khz").ToString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var khz) && double.IsFinite(khz) && khz > 0) return khz;
        error = "khz must be a positive number";
        return null;
    }

    private static readonly string[] SearchParameters = ["call", "khz", "ref"];

    /// <summary>
    /// F247: exactly one of call (3 to 20 letters, digits or "/"), khz (as on-frequency)
    /// or ref (a POTA, SOTA or WWFF reference); null with a message otherwise.
    /// </summary>
    public static SpotSearchQuery? ParseSearch(Func<string, StringValues> query, out string? error)
    {
        ArgumentNullException.ThrowIfNull(query);
        error = null;
        var given = SearchParameters.Where(name => query(name).Count > 0).ToArray();
        if (given.Length != 1 || query(given[0]).Count != 1)
        {
            error = "give exactly one of call, khz or ref";
            return null;
        }
        var value = query(given[0]).ToString();
        switch (given[0])
        {
            case "call" when SpotSearch.CallPrefix(value) is not null:
                return new SpotSearchQuery.ByCall(value);
            case "call":
                error = $"call must be {SpotSearch.MinCallLength} to {Domain.Callsigns.Callsign.MaxLength} letters, digits or /";
                return null;
            case "khz":
                return ParseFrequency(query, out error) is { } khz ? new SpotSearchQuery.OnFrequency(khz) : null;
            default:
                if (SpotSearch.IsReference(value)) return new SpotSearchQuery.OfReference(value);
                error = "ref must be a POTA, SOTA or WWFF reference";
                return null;
        }
    }

    private static string? NullIfEmpty(StringValues value) => value.ToString() is { Length: > 0 } text ? text : null;

    /// <summary>The DXCC numbers of a repeatable parameter, null when one is not a number from 1 to 999.</summary>
    private static int[]? Entities(StringValues values)
    {
        var texts = Values(values);
        return texts.All(t => Entity().IsMatch(t)) ? [.. texts.Select(t => int.Parse(t, CultureInfo.InvariantCulture))] : null;
    }

    /// <summary>"15-25", or "40-" for 40 and faster.</summary>
    private static SpeedRange? Speed(string? text, out bool bad)
    {
        bad = false;
        if (text is null) return null;
        var match = Range().Match(text);
        if (match.Success)
        {
            var min = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int? max = match.Groups[2].Length == 0 ? null : int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (max is null || max >= min) return new SpeedRange(min, max);
        }
        bad = true;
        return null;
    }

    [GeneratedRegex("^[1-9][0-9]{0,2}$")]
    private static partial Regex Entity();

    /// <summary>As SpotterArea.encode of the app and alerts.spotter_area of the backend.</summary>
    [GeneratedRegex("^(AF|AS|EU|NA|OC|SA|Z([1-9]|[1-3][0-9]|40)|D[1-9][0-9]{0,2})$")]
    private static partial Regex Area();

    [GeneratedRegex("^([0-9]{1,3})-([0-9]{0,3})$")]
    private static partial Regex Range();

    /// <summary>Repeated and comma separated values: band=20m&amp;band=40m or band=20m,40m.</summary>
    private static string[] Values(StringValues values) =>
        [.. values.SelectMany(v => (v ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct(StringComparer.Ordinal)];
}
