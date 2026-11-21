using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// USA: the weekly complete dump of the FCC ULS amateur licences (<c>l_amat.zip</c>, public domain, ~200 MB, ~822k
/// active licences on 15/11/2026). Active licences come from <c>HD.dat</c> (status <c>A</c>, expiry), the holder
/// from <c>EN.dat</c> (the licensee row, type <c>L</c>): name, city, state, ZIP. Street addresses are not read.
/// </summary>
public sealed class FccRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    public static readonly Uri Url = new("https://data.fcc.gov/download/pub/uls/complete/l_amat.zip");

    public override string Id => "fcc";

    /// <summary>822,120 active on 15/11/2026.</summary>
    public override int MinimumEntries => 500_000;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var file = await DownloadAsync(Url, cancellationToken).ConfigureAwait(false);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var active = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
        await using (var hd = await ZipMember(zip, "HD.dat").OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            await foreach (var line in LinesAsync(hd, Encoding.Latin1, cancellationToken).ConfigureAwait(false))
            {
                if (FccRegistryFormat.ActiveLicence(line) is var (id, expires)) active[id] = expires;
            }
        }
        await using var en = await ZipMember(zip, "EN.dat").OpenAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var line in LinesAsync(en, Encoding.Latin1, cancellationToken).ConfigureAwait(false))
        {
            if (FccRegistryFormat.Holder(line, active) is { } entry) yield return entry;
        }
    }
}

/// <summary>The pipe-separated rows of the ULS public access files (FCC "Public Access Database Definitions").</summary>
public static class FccRegistryFormat
{
    /// <summary>Applicant types that are not a person: B amateur club, M military recreation, R RACES.</summary>
    private static readonly HashSet<string> Clubs = ["B", "M", "R"];

    /// <summary>An <c>HD</c> row of an active licence: its system id and expiry; null for any other row.</summary>
    public static (string Id, DateOnly? Expires)? ActiveLicence(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var f = line.Split('|');
        if (f.Length < 9 || f[0] != "HD" || f[5] != "A") return null;
        return (f[1], Date(f[8]));
    }

    /// <summary>The licensee (<c>EN</c> row of type <c>L</c>) of an active licence, or null.</summary>
    public static RegistryEntry? Holder(string line, IReadOnlyDictionary<string, DateOnly?> active)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(active);
        var f = line.Split('|');
        if (f.Length < 24 || f[0] != "EN" || f[5] != "L" || !active.TryGetValue(f[1], out var expires)) return null;
        var club = Clubs.Contains(f[23]);
        var first = f[8];
        var last = f[10];
        return new RegistryEntry(f[4])
        {
            RegistryId = f[1],
            Name = club || first.Length == 0 || last.Length == 0 ? f[7] : $"{first} {last}",
            FirstName = club ? null : first,
            LastName = club ? null : last,
            City = f[16],
            Region = f[17],
            Postcode = f[18].Length >= 5 ? f[18][..5] : f[18],
            IsClub = club,
            ExpiresOn = expires,
        };
    }

    private static DateOnly? Date(string value) =>
        DateOnly.TryParseExact(value, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
