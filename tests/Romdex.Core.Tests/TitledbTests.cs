using System.Net;
using System.Text;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Plugins.Titledb;

namespace Romdex.Core.Tests;

/// <summary>The titledb catalogue plugin, against made-up lists shaped as titledb's are.</summary>
public sealed class TitledbTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("romdex-titledb-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // Kite Story, out in America and Japan, with two DLC, a demo, and its key, which is never read.
    private const string Us = """
        {
          "70010000000001": { "id": "0100ABC000010000", "name": "Kite Story™", "releaseDate": 20180301, "size": 1048576, "isDemo": false,
                              "key": "00112233445566778899aabbccddeeff", "rightsId": "0100ABC0000100000000000000000000", "description": "Kites." },
          "70050000000002": { "id": "0100ABC000011001", "name": "Kite Story DLC Pack 1", "releaseDate": 20180601, "size": 4096, "isDemo": false, "key": null },
          "70050000000003": { "id": "0100ABC000011002", "name": "Kite Story DLC Pack 2", "releaseDate": null, "size": 2048 },
          "70010000000004": { "id": "0100DEF000020000", "name": "Kite Story Demo", "releaseDate": 20180201, "size": 10, "isDemo": true },
          "70010000000005": { "id": null, "name": "Coming soon", "size": 0 }
        }
        """;

    private const string Jp = """
        { "70010000000101": { "id": "0100ABC000010000", "name": "カイトストーリー", "releaseDate": "20180215", "size": 1048576 } }
        """;

    // Versions by the game's ID, and one by its update's ID.
    private const string Versions = """
        { "0100abc000010000": { "65536": "2018-04-01", "131072": "2018-05-01" }, "0100abc000010800": { "196608": "2018-07-01" },
          "0100abc000011001": { "65536": "2018-08-01" } }
        """;

    [Fact]
    public async Task A_game_is_its_base_title_with_a_release_in_each_eshop_and_its_title_ID_as_a_serial()
    {
        var titledb = new FakeTitledb().Plugin(_folder);

        var game = await titledb.GetGameAsync("0100abc000010000", default);

        Assert.NotNull(game);
        Assert.Equal(("0100ABC000010000", "Kite Story", CatalogueGameKind.Game), (game.Id, game.Name, game.Kind));
        Assert.Equal([(CatalogueRegions.NorthAmerica, "2018-03-01"), (CatalogueRegions.Japan, "2018-02-15")], game.Releases.Select(r => (r.Region, r.Date)));
        Assert.All(game.Releases, r => Assert.Equal(("switch", "0100ABC000010000"), (r.PlatformId, r.Serial)));
        Assert.Equal(1048576, game.Files!.Single().Size);
        // A DLC isn't a game, and a demo is something else.
        Assert.Null(await titledb.GetGameAsync("0100ABC000011001", default));
        Assert.Equal(CatalogueGameKind.Other, (await titledb.GetGameAsync("0100DEF000020000", default))!.Kind);
        // Its update's or a DLC's title ID finds the game.
        Assert.Equal("0100ABC000010000", Assert.Single(await titledb.FindBySerialAsync("0100ABC000010800", default)).Id);
        Assert.Equal("0100ABC000010000", Assert.Single(await titledb.FindBySerialAsync("0100ABC000011002", default)).Id);
        // Searched by its words, on the Switch only.
        Assert.Equal("0100ABC000010000", (await titledb.SearchAsync("kite story", ["switch"], 5, default))[0].Id);
        Assert.Empty(await titledb.SearchAsync("kite story", ["ps2"], 5, default));
    }

    [Fact]
    public async Task A_game_s_add_ons_are_its_DLC_and_an_update_for_each_version()
    {
        var titledb = new FakeTitledb().Plugin(_folder);

        var addOns = await titledb.ListAddOnsAsync("0100ABC000010000", default);

        Assert.All(addOns, a => Assert.Equal("0100ABC000010000", a.ParentId));
        var dlc = addOns.Where(a => a.Kind == CatalogueGameKind.Dlc).ToList();
        Assert.Equal(["Kite Story DLC Pack 1", "Kite Story DLC Pack 2"], dlc.Select(d => d.Name));
        Assert.Equal("0100ABC000011001", dlc[0].Releases.Single().Serial);
        var updates = addOns.Where(a => a.Kind == CatalogueGameKind.Update).ToList();
        Assert.Equal([("v65536", "2018-04-01"), ("v131072", "2018-05-01"), ("v196608", "2018-07-01")],
            updates.Select(u => (u.Version!, u.Releases.Single().Date!)));
        Assert.All(updates, u => Assert.Equal("0100ABC000010800", u.Releases.Single().Serial));
    }

    [Fact]
    public async Task Only_a_small_index_is_kept_never_a_key_and_it_s_read_again_only_when_due()
    {
        var fake = new FakeTitledb();
        await fake.Plugin(_folder).GetGameAsync("0100ABC000010000", default);

        var files = Directory.GetFiles(_folder).Select(Path.GetFileName).ToList();
        Assert.Equal(["index.json"], files);
        var index = await File.ReadAllTextAsync(Path.Combine(_folder, "index.json"));
        Assert.DoesNotContain("00112233445566778899aabbccddeeff", index);
        Assert.DoesNotContain("Kites.", index);

        // Another instance reads the index, not the lists.
        var asked = fake.Requests;
        Assert.NotNull(await fake.Plugin(_folder).GetGameAsync("0100ABC000010000", default));
        Assert.Equal(asked, fake.Requests);
    }

    [Fact]
    public async Task Without_titledb_answering_what_was_read_before_stands()
    {
        var fake = new FakeTitledb();
        await fake.Plugin(_folder).GetGameAsync("0100ABC000010000", default);
        File.SetLastWriteTimeUtc(Path.Combine(_folder, "index.json"), DateTime.UtcNow.AddDays(-30));
        var index = await File.ReadAllTextAsync(Path.Combine(_folder, "index.json"));
        await File.WriteAllTextAsync(Path.Combine(_folder, "index.json"), index.Replace(DateTime.UtcNow.Year.ToString(), "2000"));

        fake.Status = HttpStatusCode.ServiceUnavailable;
        Assert.NotNull(await fake.Plugin(_folder).GetGameAsync("0100ABC000010000", default));

        // With nothing read before, it's unavailable.
        Assert.Equal(Contracts.Plugins.HealthStatus.Unhealthy, (await fake.Plugin(Directory.CreateTempSubdirectory().FullName).CheckHealthAsync(default)).Status);
    }

    private sealed class FakeTitledb : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public int Requests { get; private set; }

        public Titledb Plugin(string folder) => new(new HttpClient(this), folder, "https://titledb.test", ["US.en", "JP.ja"], TimeSpan.FromDays(7));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var body = request.RequestUri!.AbsolutePath switch
            {
                "/US.en.json" => Us,
                "/JP.ja.json" => Jp,
                "/versions.json" => Versions,
                _ => null,
            };
            return Task.FromResult(Status != HttpStatusCode.OK || body is null
                ? new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : Status)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
