using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Brazil: real rows of <c>Estacoes_Radioamador.csv</c> of 21/11/2026 (<c>Fixtures/anatel</c>; names of persons
/// fictitious, CPF/CNPJ zeroed): a person with fixed and mobile stations, two organisations, an expired licence, a
/// station without validity, a lowercase callsign, quoted fields. <c>Estacoes_SER.csv</c> is another real member.
/// </summary>
public sealed class AnatelRegistryProviderTests : IDisposable
{
    /// <summary>A big member before ours, as the real archive has (Mosaico STEL is ~110 MB compressed).</summary>
    private const int OtherMemberBytes = 3 << 20;

    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;
    private long served;

    public AnatelRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private static byte[] Archive(bool withMember = true)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var noise = new byte[OtherMemberBytes];
            new Random(154).NextBytes(noise);
            using (var other = zip.CreateEntry("Estacoes_Mosaico_STEL.csv", CompressionLevel.NoCompression).Open()) other.Write(noise);
            foreach (var name in withMember ? new[] { AnatelRegistryProvider.Member, "Estacoes_SER.csv" } : ["Estacoes_SER.csv"])
            {
                using var target = zip.CreateEntry(name).Open();
                using var source = File.OpenRead(RegistryFiles.Path("anatel", name));
                source.CopyTo(target);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>A server that answers ranges (with <c>If-Range</c>) like Anatel's; <paramref name="etag"/> may change.</summary>
    private Func<HttpRequestMessage, HttpResponseMessage> Ranged(byte[] body, Func<string> etag) => request =>
    {
        var tag = new EntityTagHeaderValue(etag());
        var range = request.Headers.Range?.Ranges.Single();
        var stale = request.Headers.IfRange?.EntityTag is { } asked && asked.Tag != tag.Tag;
        if (range is null || stale)
        {
            served += body.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body), Headers = { ETag = tag } };
        }
        var from = range.From ?? Math.Max(0, body.Length - range.To!.Value);
        var to = range.From is null ? body.Length - 1 : Math.Min(range.To ?? body.Length - 1, body.Length - 1);
        var part = body[(int)from..((int)to + 1)];
        served += part.Length;
        return new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(part) { Headers = { ContentRange = new ContentRangeHeaderValue(from, to, body.Length) } },
            Headers = { ETag = tag },
        };
    };

    private async Task<List<RegistryEntry>> ReadAsync(AnatelRegistryProvider? provider = null)
    {
        var rows = new List<RegistryEntry>();
        await foreach (var e in (provider ?? new AnatelRegistryProvider(http)).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    private Task<List<RegistryEntry>> ReadRangedAsync()
    {
        server.Serve(AnatelRegistryProvider.Url, Ranged(Archive(), () => "\"v1\""));
        return ReadAsync();
    }

    [Fact]
    public async Task Only_active_stations_are_read_one_row_per_station()
    {
        var rows = await ReadRangedAsync();

        Assert.Equal(
            ["PY2LGF", "PY2LGF", "PY2LGF", "PT2CM", "PT2CM", "PT2CM", "PY1TER", "pu1csc", "PU3JLC", "PY1URE"],
            rows.Select(r => r.Callsign));
    }

    [Fact]
    public async Task A_person_has_name_municipality_state_expiry_and_fistel()
    {
        var py2lgf = (await ReadRangedAsync())[0];

        Assert.Equal(("MARIO AUGUSTO DA SILVA", null, null, false), (py2lgf.Name, py2lgf.FirstName, py2lgf.LastName, py2lgf.IsClub));
        Assert.Equal(("Santos", "SP", (string?)null), (py2lgf.City, py2lgf.Region, py2lgf.Postcode));
        Assert.Equal(("50413026507", new DateOnly(2035, 9, 2)), (py2lgf.RegistryId, py2lgf.ExpiresOn));
    }

    [Fact]
    public async Task A_mobile_station_has_no_municipality()
    {
        var mobile = (await ReadRangedAsync())[2];

        Assert.Equal((null, null), (mobile.City, mobile.Region));
    }

    [Fact]
    public async Task A_CNPJ_holder_is_a_club()
    {
        var rows = await ReadRangedAsync();

        Assert.All(rows.Where(r => r.Callsign is "PT2CM" or "PY1TER"), r => Assert.True(r.IsClub));
        Assert.All(rows.Where(r => r.Callsign is not ("PT2CM" or "PY1TER")), r => Assert.False(r.IsClub));
        Assert.Equal(
            ("LIGA DE AMADORES BRASILEIROS DE RADIO EMISSAO - LABRE-RJ", "Rio de Janeiro", "RJ"),
            (rows[6].Name, rows[6].City, rows[6].Region));
    }

    [Fact]
    public async Task Quoted_fields_keep_their_apostrophes_and_separators()
    {
        var rows = await ReadRangedAsync();

        Assert.Equal(("JOAO PEDRO D'AVILA", "Sant'Ana do Livramento", "RS"), (rows[8].Name, rows[8].City, rows[8].Region));
        Assert.Equal(("Niterói", "RJ", new DateOnly(2030, 11, 10)), (rows[9].City, rows[9].Region, rows[9].ExpiresOn));
    }

    [Fact]
    public async Task Only_the_directory_and_the_member_are_downloaded_through_ranges()
    {
        await ReadRangedAsync();

        Assert.All(server.Requests, r => Assert.NotNull(r.Headers.Range));
        Assert.True(served < OtherMemberBytes / 2, $"{served} bytes served");
    }

    [Fact]
    public async Task Small_blocks_read_the_same_rows_with_if_range_after_the_first()
    {
        var whole = await ReadRangedAsync();
        server.Requests.Clear();

        var blocks = await ReadAsync(new AnatelRegistryProvider(http, blockSize: 512));

        Assert.Equal(whole, blocks);
        Assert.True(server.Requests.Count > 3, $"{server.Requests.Count} requests");
        Assert.All(server.Requests.Skip(1), r => Assert.Equal("\"v1\"", r.Headers.IfRange?.EntityTag?.Tag));
    }

    [Fact]
    public async Task A_server_without_ranges_gives_the_whole_archive()
    {
        server.Serve(AnatelRegistryProvider.Url, Archive());

        var rows = await ReadAsync();

        Assert.Equal(10, rows.Count);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task An_archive_replaced_during_the_read_fails()
    {
        var version = 0;
        server.Serve(AnatelRegistryProvider.Url, Ranged(Archive(), () => $"\"v{++version / 3}\""));

        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(new AnatelRegistryProvider(http, blockSize: 512)));
    }

    [Fact]
    public async Task An_archive_without_the_member_or_an_error_answer_fails()
    {
        server.Serve(AnatelRegistryProvider.Url, Ranged(Archive(withMember: false), () => "\"v1\""));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync());

        server.Serve(AnatelRegistryProvider.Url, _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<HttpRequestException>(() => ReadAsync());
        Assert.Equal(("anatel", 21_000), (new AnatelRegistryProvider(http).Id, new AnatelRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public void Columns_are_found_by_their_header_name_in_any_order()
    {
        var format = AnatelRegistryFormat.FromHeader(
            "Status da Validade;Indicativo;Município da Estação;Tipo de Identificação;Nome da Entidade;Data de Validade da Estação");

        var row = format.Station("Ativa;PY2AA;Campinas;CNPJ;RADIO CLUBE;31/12/2030")!;

        Assert.Equal(("PY2AA", "Campinas", "RADIO CLUBE", true), (row.Callsign, row.City, row.Name, row.IsClub));
        Assert.Equal((new DateOnly(2030, 12, 31), (string?)null), (row.ExpiresOn, row.Region));
    }

    [Theory]
    [InlineData("Vencida;PY2AA;31/12/2020")]
    [InlineData("N/I;PY2AA;N/I")]
    [InlineData("Ativa;N/I;31/12/2030")]
    public void Expired_or_unknown_stations_and_rows_without_callsign_are_not_read(string line) =>
        Assert.Null(AnatelRegistryFormat.FromHeader("Status da Validade;Indicativo;Data de Validade da Estação").Station(line));

    [Fact]
    public void An_active_station_with_an_unreadable_expiry_has_none() =>
        Assert.Null(AnatelRegistryFormat.FromHeader("Status da Validade;Indicativo;Data de Validade da Estação")
            .Station("Ativa;PY2AA;2030-12-31")!.ExpiresOn);

    [Fact]
    public void A_header_without_callsign_or_status_is_not_the_stations_file() =>
        Assert.Throws<InvalidDataException>(() => AnatelRegistryFormat.FromHeader("Indicativo;Nome da Entidade"));

    [Fact]
    public void Doubled_quotes_are_one_quote() =>
        Assert.Equal(["a", "b \"c\"; d", ""], AnatelRegistryFormat.Fields("a;\"b \"\"c\"\"; d\";"));
}
