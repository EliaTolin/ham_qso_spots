using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Brazil: the licensed stations of Anatel's open data (Dados Abertos Anatel, open licence, source to be credited:
/// "Fonte: Anatel"). The archive <c>estacoes_licenciadas.zip</c> (~225 MB, ~10 GB unzipped) holds one CSV per
/// service; only <c>Estacoes_Radioamador.csv</c> (~3 MB compressed) is read, through HTTP Range requests on the zip's
/// central directory and that member (the whole archive is downloaded only when the server ignores ranges). One row
/// per station (fixed, mobile, repeater): 71,328 rows, 52,634 of them "Ativa", on 21/11/2026. The CPF/CNPJ numbers and
/// the addresses are not read.
/// </summary>
public sealed class AnatelRegistryProvider : CallsignRegistryProvider
{
    public static readonly Uri Url = new("https://www.anatel.gov.br/dadosabertos/paineis_de_dados/outorga_e_licenciamento/estacoes_licenciadas.zip");

    /// <summary>The member of the archive with the amateur stations.</summary>
    public const string Member = "Estacoes_Radioamador.csv";

    private readonly int blockSize;

    public AnatelRegistryProvider(HttpClient http)
        : this(http, HttpRangeStream.DefaultBlockSize)
    {
    }

    internal AnatelRegistryProvider(HttpClient http, int blockSize)
        : base(http) => this.blockSize = blockSize;

    public override string Id => "anatel";

    /// <summary>35,370 distinct callsigns with an active station on 21/11/2026.</summary>
    public override int MinimumEntries => 21_000;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var archive = await HttpRangeStream.OpenAsync(Http, Url, blockSize, cancellationToken).ConfigureAwait(false)
            ?? (Stream)await DownloadAsync(Url, cancellationToken).ConfigureAwait(false);
        await using var zip = await ZipArchive.CreateAsync(archive, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
        await using var csv = await ZipMember(zip, Member).OpenAsync(cancellationToken).ConfigureAwait(false);
        AnatelRegistryFormat? format = null;
        await foreach (var line in LinesAsync(csv, Encoding.UTF8, cancellationToken).ConfigureAwait(false))
        {
            if (format is null)
            {
                format = AnatelRegistryFormat.FromHeader(line);
            }
            else if (format.Station(line) is { } entry)
            {
                yield return entry;
            }
        }
    }
}

/// <summary>
/// The <c>;</c>-separated rows of <c>Estacoes_Radioamador.csv</c>, columns found by their header name. Fields with an
/// apostrophe or a <c>;</c> are quoted ("Sant'Ana do Livramento", the repeaters' frequency lists); "N/A" and "N/I"
/// (not applicable, not informed) are no value.
/// </summary>
public sealed class AnatelRegistryFormat
{
    private const string IdType = "Tipo de Identificação";
    private const string Name = "Nome da Entidade";
    private const string Fistel = "Fistel do Serviço da Estação";
    private const string Callsign = "Indicativo";
    private const string City = "Município da Estação";
    private const string Region = "UF da Estação";
    private const string Expiry = "Data de Validade da Estação";
    private const string Status = "Status da Validade";

    private readonly Dictionary<string, int> columns;

    private AnatelRegistryFormat(Dictionary<string, int> columns) => this.columns = columns;

    /// <summary>The format of the header line; the callsign and the validity status must be there.</summary>
    public static AnatelRegistryFormat FromHeader(string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        var names = Fields(header.TrimStart('﻿'));
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < names.Count; i++) columns.TryAdd(names[i].Trim(), i);
        foreach (var required in new[] { Callsign, Status })
        {
            if (!columns.ContainsKey(required)) throw new InvalidDataException($"Anatel: no \"{required}\" column");
        }
        return new AnatelRegistryFormat(columns);
    }

    /// <summary>
    /// The station of a row whose validity is "Ativa"; null for any other ("Vencida" expired, "N/I" without a
    /// validity date). A CNPJ holder is an organisation (club, LABRE, school, city): <see cref="RegistryEntry.IsClub"/>.
    /// </summary>
    public RegistryEntry? Station(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var f = Fields(line);
        if (!string.Equals(Field(f, Status), "Ativa", StringComparison.OrdinalIgnoreCase)) return null;
        if (Field(f, Callsign) is not { } callsign) return null;
        return new RegistryEntry(callsign)
        {
            RegistryId = Field(f, Fistel),
            Name = Field(f, Name),
            City = Field(f, City),
            Region = Field(f, Region),
            IsClub = string.Equals(Field(f, IdType), "CNPJ", StringComparison.OrdinalIgnoreCase),
            ExpiresOn = Date(Field(f, Expiry)),
        };
    }

    /// <summary>The fields of a <c>;</c>-separated line, with the quotes of quoted fields removed (<c>""</c> is one quote).</summary>
    public static IReadOnlyList<string> Fields(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < line.Length && line[i + 1] == '"') field.Append(line[++i]);
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ';')
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else field.Append(c);
        }
        fields.Add(field.ToString());
        return fields;
    }

    private string? Field(IReadOnlyList<string> fields, string column)
    {
        if (!columns.TryGetValue(column, out var i) || i >= fields.Count) return null;
        var value = fields[i].Trim();
        return value.Length == 0 || value is "N/A" or "N/I" ? null : value;
    }

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}

/// <summary>
/// A remote file read through HTTP Range requests, one block at a time, so that a zip reader seeks to its central
/// directory and to one member without downloading the rest. Every block after the first is asked with
/// <c>If-Range</c>: a file replaced during the read fails instead of mixing two versions.
/// </summary>
internal sealed class HttpRangeStream : Stream
{
    public const int DefaultBlockSize = 1 << 20;

    private readonly HttpClient http;
    private readonly Uri url;
    private readonly int blockSize;
    private readonly RangeConditionHeaderValue? validator;
    private byte[] block;
    private long blockStart;
    private long position;

    private HttpRangeStream(HttpClient http, Uri url, int blockSize, long length, RangeConditionHeaderValue? validator, byte[] block, long blockStart)
    {
        this.http = http;
        this.url = url;
        this.blockSize = blockSize;
        this.validator = validator;
        this.block = block;
        this.blockStart = blockStart;
        Length = length;
    }

    /// <summary>
    /// The file at <paramref name="url"/>, its last block already read (where a zip keeps its directory); null when
    /// the server does not answer ranges (then the file has to be downloaded whole).
    /// </summary>
    public static async Task<HttpRangeStream?> OpenAsync(HttpClient http, Uri url, int blockSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentOutOfRangeException.ThrowIfLessThan(blockSize, 1);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue { Ranges = { new RangeItemHeaderValue(null, blockSize) } };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.PartialContent
            || response.Content.Headers.ContentRange is not { From: { } from, Length: { } length })
        {
            response.EnsureSuccessStatusCode();
            return null;
        }
        var validator = response.Headers.ETag is { IsWeak: false } etag
            ? new RangeConditionHeaderValue(etag)
            : response.Content.Headers.LastModified is { } modified ? new RangeConditionHeaderValue(modified) : null;
        var block = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return new HttpRangeStream(http, url, blockSize, length, validator, block, from);
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            position = value;
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => position + offset,
        SeekOrigin.End => Length + offset,
        _ => throw new ArgumentOutOfRangeException(nameof(origin)),
    };

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (position >= Length || buffer.IsEmpty) return 0;
        if (position < blockStart || position >= blockStart + block.Length)
        {
            await FetchAsync(position, cancellationToken).ConfigureAwait(false);
        }
        var offset = (int)(position - blockStart);
        var count = Math.Min(buffer.Length, block.Length - offset);
        block.AsMemory(offset, count).CopyTo(buffer);
        position += count;
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>The zip reader reads asynchronously; a synchronous read waits for the same request.</summary>
    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private async Task FetchAsync(long start, CancellationToken cancellationToken)
    {
        var end = Math.Min(start + blockSize, Length) - 1;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        request.Headers.IfRange = validator;
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != start)
        {
            throw new InvalidDataException($"{url} changed while it was read, or stopped answering ranges");
        }
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length != end - start + 1) throw new InvalidDataException($"{url}: {bytes.Length} bytes for the range {start}-{end}");
        block = bytes;
        blockStart = start;
    }
}
