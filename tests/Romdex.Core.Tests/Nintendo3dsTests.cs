using System.Buffers.Binary;
using System.Net;
using System.Text;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Plugins.Nintendo3ds;

namespace Romdex.Core.Tests;

/// <summary>The Nintendo 3DS catalogue plugin, against made-up lists shaped as 3dsdb's and hax0kartik's are, and TMDs made as Nintendo's are.</summary>
public sealed class Nintendo3dsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("romdex-3ds-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Cartridges = """
        <?xml version="1.0" encoding="UTF-8" standalone="no"?>
        <releases>
        <release><id>1</id><name>Kite Story 3D</name><publisher>Kites</publisher><region>USA</region><serial>CTR-AKSE</serial>
          <titleid>0004000000123400</titleid><releasename>Kite_Story_3D_USA_3DS-GRP</releasename><filename>grp-ks3d</filename><type>1</type></release>
        <release><id>2</id><name>Kite Story 3D</name><region>EUR</region><serial>CTR-AKSP</serial><titleid>0004000000123500</titleid><type>1</type></release>
        <release><id>3</id><name>Kite Story 3D (DEMO)</name><region>USA</region><serial>CTR-HKSE</serial><titleid>0004000000999900</titleid><type>2</type></release>
        <release><id>4</id><name>Kite Story 3D (Update 1.1)</name><region>USA</region><serial>CTR-AKSE</serial><titleid>0004000E00123400</titleid><type>3</type></release>
        </releases>
        """;

    private const string UsEshop = """
        [ { "Name": "Kite Story 3D", "UID": "1", "TitleID": "0004000000123400", "Version": "0", "Size": "1 MB", "Product Code": "CTR-N-AKSE", "Publisher": "Kites" },
          { "Name": "Kite Story 3D Update", "TitleID": "0004000E00123400", "Version": "1040" },
          { "Name": "Pocket Kite", "UID": "2", "TitleID": "0004000000777700", "Version": "0", "Product Code": "CTR-N-JPKE" } ]
        """;

    /// <summary>A TMD as the 3DS has it: RSA-2048 with SHA-256, a version, and one content.</summary>
    internal static byte[] MadeTmd(ushort version, long size, byte hashByte)
    {
        const int header = 4 + 0x100 + 0x3C;
        var tmd = new byte[header + 0xC4 + 64 * 0x24 + 0x30];
        BinaryPrimitives.WriteUInt32BigEndian(tmd, 0x10004);
        BinaryPrimitives.WriteUInt16BigEndian(tmd.AsSpan(header + 0x9C), version);
        BinaryPrimitives.WriteUInt16BigEndian(tmd.AsSpan(header + 0x9E), 1);
        var chunk = tmd.AsSpan(header + 0xC4 + 64 * 0x24);
        BinaryPrimitives.WriteUInt32BigEndian(chunk, 0x0000002A);
        BinaryPrimitives.WriteUInt64BigEndian(chunk[8..], (ulong)size);
        chunk.Slice(16, 32).Fill(hashByte);
        return tmd;
    }

    [Fact]
    public void A_TMD_gives_its_title_s_version_and_each_content_s_size_and_hash()
    {
        var tmd = Nintendo3ds.ReadTmd(MadeTmd(2080, 123456, 0xAB))!;

        Assert.Equal(2080, tmd.Version);
        Assert.Equal("v2080", Nintendo3ds.Shown(2080));
        var file = Assert.Single(tmd.Files);
        Assert.Equal(("0000002a", 123456L, string.Concat(Enumerable.Repeat("ab", 32))), (file.Name, file.Size!.Value, file.Hashes!["sha256"]));
        Assert.Null(Nintendo3ds.ReadTmd(new byte[10]));
    }

    [Fact]
    public async Task A_game_is_found_by_its_title_ID_or_its_product_code_however_it_s_written()
    {
        var plugin = new Fake3ds().Plugin(_folder);

        var game = await plugin.GetGameAsync("0004000000123400", default);
        Assert.NotNull(game);
        Assert.Equal("Kite Story 3D", game.Name);
        Assert.Equal([(CatalogueRegions.NorthAmerica, "CTR-AKSE"), (CatalogueRegions.NorthAmerica, "CTR-N-AKSE")], game.Releases.Select(r => (r.Region, r.Serial)));
        // As a DAT writes it, with its kind; and by its update's title ID.
        Assert.Equal("0004000000123400", Assert.Single(await plugin.FindBySerialAsync("CTRPAKSE", default)).Id);
        Assert.Equal("0004000000123400", Assert.Single(await plugin.FindBySerialAsync("0004000E00123400", default)).Id);
        // A demo isn't a game; an eShop-only one is.
        Assert.Null(await plugin.GetGameAsync("0004000000999900", default));
        Assert.NotNull(await plugin.GetGameAsync("0004000000777700", default));
        // Never what a scene release was called.
        Assert.DoesNotContain("GRP", await File.ReadAllTextAsync(Path.Combine(_folder, "index.json")));
    }

    [Fact]
    public async Task A_game_s_update_and_DLC_are_as_Nintendo_s_CDN_has_them()
    {
        var fake = new Fake3ds();
        var plugin = fake.Plugin(_folder);

        var addOns = await plugin.ListAddOnsAsync("0004000000123400", default);

        Assert.All(addOns, a => Assert.Equal("0004000000123400", a.ParentId));
        // One version from the eShop's list, and the latest from the CDN, with its content's size; not the one a
        // cartridge's name says, which is the maker's numbering.
        var updates = addOns.Where(a => a.Kind == CatalogueGameKind.Update).ToList();
        Assert.Equal(["v1040", "v2080"], updates.Select(u => u.Version));
        Assert.Equal(5000, updates[1].Files!.Single().Size);
        var dlc = Assert.Single(addOns, a => a.Kind == CatalogueGameKind.Dlc);
        Assert.Equal(("0004008C00123400", "Kite Story 3D DLC"), (dlc.Id, dlc.Name));
        // A game with neither has none.
        Assert.Empty(await plugin.ListAddOnsAsync("0004000000777700", default));
    }

    private sealed class Fake3ds : HttpMessageHandler
    {
        public Nintendo3ds Plugin(string folder) =>
            new(new HttpClient(this), folder, "https://3dsdb.test/xml.php", "https://eshop.test/jsons", "http://cdn.test/ccs/download", TimeSpan.FromDays(7));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            HttpResponseMessage response = path switch
            {
                "/xml.php" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Cartridges, Encoding.UTF8, "text/xml") },
                "/jsons/list_US.json" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(UsEshop) },
                "/jsons/list_GB.json" or "/jsons/list_JP.json" or "/jsons/list_KR.json" or "/jsons/list_TW.json" =>
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
                "/ccs/download/0004000E00123400/tmd" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(MadeTmd(2080, 5000, 1)) },
                "/ccs/download/0004008C00123400/tmd" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(MadeTmd(16, 700, 2)) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
            return Task.FromResult(response);
        }
    }
}
