using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Plugins.PlayStation;

namespace Romdex.Core.Tests;

/// <summary>The PlayStation catalogue plugin, against made-up lists shaped as NoPayStation's are, and a made-up update server shaped as Sony's is.</summary>
public sealed class PlayStationTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("romdex-psn-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly string Ps3Games = "Title ID\tRegion\tName\tPKG direct link\tRAP\tContent ID\tLast Modification Date\tDownload .RAP file\tFile Size\tSHA256\n"
                                    + "NPUB30001\tUS\tKite Story HD™\thttp://zeus.example/a.pkg\t00112233445566778899AABBCCDDEEFF\tUP0001-NPUB30001_00-KITESTORYHD00000\t2018-01-01 00:00:00\t\t1048576\t"
                                    + new string('A', 64) + "\n"
                                    + "NPEB30001\tEU\tKite Story HD\tMISSING\tMISSING\tEP0001-NPEB30001_00-KITESTORYHD00000\t\t\t\t\n";

    private const string Ps3Dlcs = "Title ID\tRegion\tName\tPKG direct link\tRAP\tContent ID\tLast Modification Date\tDownload .RAP file\tFile Size\tSHA256\n"
                                   + "BLUS30443\tUS\tKite Story - Windy Day\thttp://zeus.example/b.pkg\tFFEEDDCCBBAA99887766554433221100\tUP0001-BLUS30443_00-WINDYDAY00000000\t\t\t2048\t\n";

    private const string VitaUpdates = "Title ID\tRegion\tName\tUpdate Version\tRequired FW VERSION\tPKG direct link\tLast Modification Date\tFile Size\tSHA256\n"
                                       + "PCSA00001\tUS\tKite Story Go\t1.01\t1.52\thttp://gs.example/u.pkg\t\t4096\t\n";

    private const string VitaGames = "Title ID\tRegion\tName\tPKG direct link\tzRIF\tContent ID\tLast Modification Date\tOriginal Name\tFile Size\tSHA256\tRequired FW\tApp Version\n"
                                     + "PCSA00001\tUS\tKite Story Go\thttp://zeus.example/c.pkg\tKO5ifR1dQ+secret\tUP0001-PCSA00001_00-KITEGO0000000000\t\t\t8192\t\t\t\n";

    private const string PspGames = "Title ID\tRegion\tType\tName\tPKG direct link\tContent ID\tLast Modification Date\tRAP\tDownload .RAP file\tFile Size\tSHA256\n"
                                    + "NPUG00001\tUS\tPSP\tKite Story Pocket\t\t\t\t\t\t\t\n"
                                    + "NPUF30007\tUS\tPC Engine\tBomberman '94 (PC Engine)\t\t\t\t\t\t\t\n";

    private const string VersionXml = """
        <?xml version='1.0' encoding='UTF-8'?>
        <titlepatch status="alive" titleid="BLUS30443"><tag name="BLUS30443_T2" popup="true" signoff="true">
        <package version="01.01" size="1000" sha1sum="AB12" url="http://b0.example/p1.pkg" ps3_system_ver="03.4000"/>
        <package version="01.02" size="2000" sha1sum="CD34" url="http://b0.example/p2.pkg" ps3_system_ver="03.4000"><paramsfo><TITLE>Kite Story™ 1.02</TITLE></paramsfo></package>
        </tag></titlepatch>
        """;

    [Fact]
    public async Task A_game_is_one_title_ID_with_its_region_and_never_its_licence_or_link()
    {
        var psn = new FakePsn().Plugin(_folder);

        var game = await psn.GetGameAsync("npub30001", default);

        Assert.NotNull(game);
        Assert.Equal(("NPUB30001", "Kite Story HD", CatalogueGameKind.Game), (game.Id, game.Name, game.Kind));
        Assert.Equal(("ps3", CatalogueRegions.NorthAmerica, "NPUB30001"), (game.Releases.Single().PlatformId, game.Releases.Single().Region, game.Releases.Single().Serial));
        Assert.Equal(("UP0001-NPUB30001_00-KITESTORYHD00000", 1048576L), (game.Files!.Single().Name, game.Files!.Single().Size));
        Assert.Equal(new string('a', 64), game.Files!.Single().Hashes!["sha256"]);
        // Each region is a game of its own, found by its title ID however it's written.
        Assert.Equal("NPEB30001", Assert.Single(await psn.FindBySerialAsync("NPEB-30001", default)).Id);
        // Only the PSP's own games.
        Assert.Equal(["NPUG00001"], (await psn.SearchAsync("Pocket", ["psp"], 5, default)).Select(g => g.Id));
        Assert.Empty(await psn.SearchAsync("Bomberman", ["psp"], 5, default));

        var index = await File.ReadAllTextAsync(Path.Combine(_folder, "index.json"));
        foreach (var secret in new[] { "00112233445566778899AABBCCDDEEFF", "FFEEDDCCBBAA99887766554433221100", "KO5ifR1dQ", "zeus.example", "gs.example" })
            Assert.DoesNotContain(secret, index);
        Assert.Equal(["index.json"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_PS3_disc_s_DLC_are_NoPayStation_s_and_its_updates_Sony_s()
    {
        var fake = new FakePsn();
        var psn = fake.Plugin(_folder);

        // NoPayStation doesn't list the disc; Sony's update server names it.
        var game = Assert.Single(await psn.FindBySerialAsync("BLUS-30443", default));
        Assert.Equal(("BLUS30443", "Kite Story", CatalogueRegions.NorthAmerica), (game.Id, game.Name, game.Releases.Single().Region));

        var addOns = await psn.ListAddOnsAsync("BLUS30443", default);
        var dlc = Assert.Single(addOns, a => a.Kind == CatalogueGameKind.Dlc);
        Assert.Equal(("UP0001-BLUS30443_00-WINDYDAY00000000", "Kite Story - Windy Day"), (dlc.Id, dlc.Name));
        var updates = addOns.Where(a => a.Kind == CatalogueGameKind.Update).ToList();
        Assert.Equal([("01.01", 1000L, "ab12"), ("01.02", 2000L, "cd34")],
            updates.Select(u => (u.Version!, u.Files!.Single().Size!.Value, u.Files!.Single().Hashes!["sha1"])));
        Assert.All(addOns, a => Assert.Equal("BLUS30443", a.ParentId));
        Assert.Contains("https://sony.test/tpl/np/BLUS30443/BLUS30443-ver.xml", fake.Asked);

        // A disc with no updates and no listing isn't a game it knows; one Sony can't answer for is tried again later.
        Assert.Empty(await psn.FindBySerialAsync("BLES99999", default));
        fake.SonyStatus = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsAsync<CatalogueUnavailableException>(() => psn.ListAddOnsAsync("BLUS30443", default));
    }

    [Fact]
    public async Task A_Vita_game_s_updates_are_NoPayStation_s_by_version()
    {
        var psn = new FakePsn().Plugin(_folder);

        var update = Assert.Single(await psn.ListAddOnsAsync("PCSA00001", default));

        Assert.Equal(("PCSA00001:1.01", CatalogueGameKind.Update, "1.01", "psv"), (update.Id, update.Kind, update.Version, update.Releases.Single().PlatformId));
    }

    [Fact]
    public void Sony_s_root_is_trusted_for_its_server_alone_and_nothing_else_is()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=*.ww.np.dl.playstation.net", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // A certificate from another root, however it's named, isn't trusted.
        Assert.False(PlayStation.TrustSony(this, made, null, SslPolicyErrors.RemoteCertificateChainErrors));
        // Nor is one for another name, whoever signed it.
        Assert.False(PlayStation.TrustSony(this, made, null, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors));
        // One the system trusts already stands.
        Assert.True(PlayStation.TrustSony(this, made, null, SslPolicyErrors.None));
    }

    private sealed class FakePsn : HttpMessageHandler
    {
        public HttpStatusCode SonyStatus { get; set; } = HttpStatusCode.OK;
        public List<string> Asked { get; } = [];

        public PlayStation Plugin(string folder) =>
            new(new HttpClient(this), new HttpClient(this), folder, "https://nps.test/tsv", "https://sony.test/tpl/np", TimeSpan.FromDays(7));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Asked.Add(url);
            if (request.RequestUri.Host == "sony.test")
            {
                if (SonyStatus != HttpStatusCode.OK)
                    return Task.FromResult(new HttpResponseMessage(SonyStatus));
                // Sony answers a title with no updates with nothing.
                var xml = url.EndsWith("/BLUS30443-ver.xml", StringComparison.Ordinal) ? VersionXml : "";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "text/xml") });
            }
            var body = request.RequestUri.AbsolutePath switch
            {
                "/tsv/PS3_GAMES.tsv" => Ps3Games,
                "/tsv/PS3_DLCS.tsv" => Ps3Dlcs,
                "/tsv/PSV_GAMES.tsv" => VitaGames,
                "/tsv/PSV_UPDATES.tsv" => VitaUpdates,
                "/tsv/PSP_GAMES.tsv" => PspGames,
                _ => "Title ID\tRegion\tName\n",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
