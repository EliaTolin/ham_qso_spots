using System.Text.Json;
using HamQso.Spots.Application.PskReporter;
using HamQso.Spots.Domain.PskReporter;

namespace HamQso.Spots.Host;

/// <summary>
/// The JSON of GET /v1/psk (F346): snake_case, times in UTC with "Z", every field always present (null when
/// unknown). Checked against the shared fixture psk_sse_v1.txt.
/// </summary>
public static class PskJson
{
    /// <summary>The data of the "event: snapshot".</summary>
    public static string Snapshot(PskWatch watch)
    {
        ArgumentNullException.ThrowIfNull(watch);
        return JsonSerializer.Serialize(new { server_time = JsonTime.Millis(watch.At), stations = watch.Snapshot.Select(Station) });
    }

    /// <summary>The data of an "event: heard".</summary>
    public static string Heard(PskHearing hearing)
    {
        ArgumentNullException.ThrowIfNull(hearing);
        return JsonSerializer.Serialize(Station(hearing));
    }

    private static object Station(PskHearing h) => new
    {
        call = h.Call,
        locator = h.Locator,
        lat = h.Lat,
        lon = h.Lon,
        dxcc = h.Dxcc,
        continent = h.Continent,
        band = h.Band,
        frequency_khz = h.FrequencyKhz,
        mode = h.Mode,
        snr_db = h.SnrDb,
        heard_at = JsonTime.Seconds(h.HeardAt),
        received_at = JsonTime.Millis(h.ReceivedAt),
    };
}
