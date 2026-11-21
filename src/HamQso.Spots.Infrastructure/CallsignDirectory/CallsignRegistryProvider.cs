using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory;

/// <summary>
/// F154: what every register provider shares: the HTTP client (HamQSO user agent, long timeout for the big files),
/// downloads to a temporary file deleted on close (the FCC zip is ~200 MB: never in memory), zip members and text
/// lines in the register's encoding. A provider only knows its URL and its format.
/// </summary>
public abstract class CallsignRegistryProvider(HttpClient http) : ICallsignRegistryProvider
{
    /// <summary>Name of the HTTP client of the providers (see <see cref="ConfigureClient"/>).</summary>
    public const string ClientName = "callsign-registries";

    public abstract string Id { get; }

    public abstract int MinimumEntries { get; }

    protected HttpClient Http => http;

    public abstract IAsyncEnumerable<RegistryEntry> ReadAsync(CancellationToken cancellationToken);

    public static void ConfigureClient(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Sources.SpotSourceFactory.UserAgent);
        client.Timeout = TimeSpan.FromMinutes(15);
    }

    /// <summary>The body of <paramref name="url"/> in a temporary file, deleted when the stream is disposed.</summary>
    protected async Task<FileStream> DownloadAsync(Uri url, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var file = new FileStream(
            Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        try
        {
            await response.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            file.Position = 0;
            return file;
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The member of <paramref name="zip"/> whose name ends with <paramref name="name"/> (any folder, any case).</summary>
    protected static ZipArchiveEntry ZipMember(ZipArchive zip, string name)
    {
        ArgumentNullException.ThrowIfNull(zip);
        return zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"{name} is not in the archive");
    }

    /// <summary>The lines of <paramref name="stream"/> in <paramref name="encoding"/>, without the line ends.</summary>
    protected static async IAsyncEnumerable<string> LinesAsync(
        Stream stream,
        Encoding encoding,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            yield return line;
        }
    }
}
