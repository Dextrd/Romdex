using System.Net;
using System.Text;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Plugins.Igdb;

namespace Romdex.Core.Tests;

/// <summary>The IGDB catalogue plugin, against a made-up IGDB that answers as the real one's documentation says.</summary>
public sealed class IgdbTests
{
    // Kite Story: out in North America on a day, in Europe in a month, in Japan in a year only, and on a third platform
    // without a date. Its Japanese name, and its DLC's parent, as IGDB gives them.
    private const string KiteStory = """
        {
          "id": 1001, "name": "Kite Story", "slug": "kite-story", "game_type": 0, "updated_at": 1700000000,
          "platforms": [8, 11, 6],
          "alternative_names": [{ "id": 1, "name": "Kaito Sutōrī", "comment": "Japanese title" }, { "id": 2, "name": "KS" }],
          "cover": { "id": 77, "image_id": "co1abc" },
          "screenshots": [{ "id": 90, "image_id": "sc1" }, { "id": 91, "image_id": "sc2" }],
          "release_dates": [
            { "id": 1, "platform": 8, "date": 1096329600, "y": 2004, "m": 9, "date_format": 0, "release_region": 2, "status": 6 },
            { "id": 2, "platform": 8, "date": 1096588800, "y": 2004, "m": 10, "date_format": 1, "release_region": 1 },
            { "id": 3, "platform": 11, "date": 1104537600, "y": 2005, "m": 1, "date_format": 2, "release_region": 5 },
            { "id": 4, "platform": 8, "y": 2006, "date_format": 7, "release_region": 8, "status": 3 }
          ]
        }
        """;

    [Fact]
    public async Task A_game_has_its_releases_by_platform_region_and_date_as_precisely_as_IGDB_knows()
    {
        var igdb = new FakeIgdb { Games = [KiteStory] };
        var game = await igdb.Plugin().GetGameAsync("1001", default);

        Assert.NotNull(game);
        Assert.Equal("1001", game.Id);
        Assert.Equal("Kite Story", game.Name);
        Assert.Equal(CatalogueGameKind.Game, game.Kind);
        Assert.Equal(
        [
            new CatalogueRelease("8", CatalogueRegions.NorthAmerica, "2004-09-28"),
            new CatalogueRelease("8", CatalogueRegions.Europe, "2004-10"),
            new CatalogueRelease("11", CatalogueRegions.Japan, "2005"),
            // A date to be decided is no date; a cancelled release says so.
            new CatalogueRelease("8", CatalogueRegions.Worldwide, null, CatalogueReleaseStatus.Cancelled),
            // A platform it's on without a release date of its own.
            new CatalogueRelease("6"),
        ], game.Releases);
        Assert.Equal([new CatalogueName("Kaito Sutōrī", "Japanese title"), new CatalogueName("KS")], game.OtherNames);
        Assert.Equal("1001", game.Ids!["igdb"]);
        Assert.Equal("kite-story", game.Ids["igdb-slug"]);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), game.Changed);
        Assert.Equal("https://images.igdb.com/igdb/image/upload/t_cover_big/co1abc.jpg", game.Cover);
        Assert.Equal(["https://images.igdb.com/igdb/image/upload/t_screenshot_big/sc1.jpg", "https://images.igdb.com/igdb/image/upload/t_screenshot_big/sc2.jpg"],
            game.Screenshots);
    }

    [Fact]
    public async Task A_date_without_a_format_is_as_precise_as_IGDB_writes_it_for_people()
    {
        var igdb = new FakeIgdb
        {
            Games = ["""
                { "id": 1219, "name": "Kingdom Hearts", "game_type": 0, "release_dates": [
                  { "platform": 8, "date": 1032220800, "y": 2002, "m": 9, "human": "Sep 17, 2002", "release_region": 2 },
                  { "platform": 8, "date": 1037836800, "y": 2002, "m": 11, "human": "Nov 2002", "release_region": 1 },
                  { "platform": 8, "date": 1033344000, "y": 2002, "m": 9, "human": "Q3 2002", "release_region": 3 },
                  { "platform": 8, "y": 2003, "human": "TBD", "release_region": 5 }
                ] }
                """],
        };
        var game = await igdb.Plugin().GetGameAsync("1219", default);

        Assert.Equal(["2002-09-17", "2002-11", "2002", null], game!.Releases.Select(r => r.Date));
    }

    [Fact]
    public async Task A_DLC_says_which_game_it_belongs_to()
    {
        var igdb = new FakeIgdb { Games = ["""{ "id": 1002, "name": "Kite Story: Windy Day", "game_type": 1, "parent_game": 1001 }"""] };
        var game = await igdb.Plugin().GetGameAsync("1002", default);

        Assert.Equal(CatalogueGameKind.Dlc, game!.Kind);
        Assert.Equal("1001", game.ParentId);
        // No cover: none, rather than an address that isn't there.
        Assert.Null(game.Cover);
        Assert.Empty(game.Screenshots!);
    }

    [Fact]
    public async Task A_game_s_add_ons_are_the_games_it_s_the_parent_of_but_not_a_remaster()
    {
        var igdb = new FakeIgdb
        {
            Games =
            [
                """{ "id": 1002, "name": "Kite Story: Windy Day", "game_type": 1, "parent_game": 1001 }""",
                """{ "id": 1003, "name": "Kite Story Deluxe", "game_type": 9, "parent_game": 1001 }""",
            ],
        };

        var addOns = await igdb.Plugin().ListAddOnsAsync("1001", default);

        var dlc = Assert.Single(addOns);
        Assert.Equal(("1002", "1001", CatalogueGameKind.Dlc), (dlc.Id, dlc.ParentId, dlc.Kind));
        Assert.Contains("where parent_game = 1001;", igdb.Bodies["games"].Single());
    }

    [Fact]
    public async Task An_older_entry_with_only_IGDB_s_old_numbers_reads_the_same()
    {
        var igdb = new FakeIgdb
        {
            Games = ["""
                { "id": 1003, "name": "Kite Story Deluxe", "category": 9, "version_parent": 1001,
                  "release_dates": [{ "platform": 8, "date": 1096329600, "y": 2004, "m": 9, "category": 1, "region": 2 }] }
                """],
        };
        var game = await igdb.Plugin().GetGameAsync("1003", default);

        Assert.Equal(CatalogueGameKind.Remaster, game!.Kind);
        Assert.Equal("1001", game.VersionOfId);
        Assert.Equal([new CatalogueRelease("8", CatalogueRegions.NorthAmerica, "2004-09")], game.Releases);
    }

    [Fact]
    public async Task A_platform_s_games_come_a_page_at_a_time_by_ID_with_only_what_changed_when_asked()
    {
        var igdb = new FakeIgdb { Games = Enumerable.Range(1, Igdb.PageSize).Select(i => $$"""{ "id": {{i}}, "name": "Game {{i}}" }""").ToList() };
        var plugin = igdb.Plugin();

        var first = await plugin.ListGamesAsync("8", DateTimeOffset.FromUnixTimeSeconds(1600000000), null, default);
        Assert.Equal(Igdb.PageSize, first.Games.Count);
        Assert.Equal("500", first.Next);
        Assert.Contains("where platforms = (8) & updated_at > 1600000000; sort id asc; limit 500;", igdb.Bodies["games"][^1]);

        igdb.Games = ["""{ "id": 501, "name": "Game 501" }"""];
        var second = await plugin.ListGamesAsync("8", null, first.Next, default);
        Assert.Single(second.Games);
        Assert.Null(second.Next);
        Assert.Contains("where platforms = (8) & id > 500;", igdb.Bodies["games"][^1]);
    }

    [Fact]
    public async Task Searching_quotes_the_text_so_it_can_t_change_the_query()
    {
        var igdb = new FakeIgdb { Games = [KiteStory] };
        var found = await igdb.Plugin().SearchAsync("Kite \"Story\"; limit 1", ["8", "11"], 10, default);

        Assert.Single(found);
        Assert.StartsWith("search \"Kite \\\"Story\\\"; limit 1\";", igdb.Bodies["games"][^1]);
        Assert.Contains("where platforms = (8,11); limit 10;", igdb.Bodies["games"][^1]);
    }

    [Fact]
    public async Task Platforms_have_their_short_and_other_names()
    {
        var igdb = new FakeIgdb
        {
            Platforms = ["""{ "id": 18, "name": "Nintendo Entertainment System", "abbreviation": "NES", "alternative_name": "Famicom, FC" }"""],
        };
        var platform = Assert.Single(await igdb.Plugin().ListPlatformsAsync(default));

        Assert.Equal("18", platform.Id);
        Assert.Equal("Nintendo Entertainment System", platform.Name);
        Assert.Equal("NES", platform.Abbreviation);
        Assert.Equal(["Famicom", "FC"], platform.AlsoKnownAs);
    }

    [Fact]
    public async Task One_token_is_asked_for_and_sent_with_the_client_ID_on_every_request()
    {
        var igdb = new FakeIgdb { Games = [KiteStory] };
        var plugin = igdb.Plugin();
        await plugin.GetGameAsync("1001", default);
        await plugin.GetGameAsync("1001", default);

        Assert.Equal(1, igdb.Tokens);
        Assert.Equal("client_id=id&client_secret=secret&grant_type=client_credentials", igdb.TokenBody);
        Assert.All(igdb.Headers, h => Assert.Equal(("id", "Bearer token-1"), h));
    }

    [Fact]
    public async Task A_token_Twitch_took_back_is_asked_for_again_once()
    {
        var igdb = new FakeIgdb { Games = [KiteStory], RefuseToken = "token-1" };
        var game = await igdb.Plugin().GetGameAsync("1001", default);

        Assert.NotNull(game);
        Assert.Equal(2, igdb.Tokens);
    }

    [Fact]
    public async Task A_busy_IGDB_means_try_again_later()
    {
        var igdb = new FakeIgdb { Status = HttpStatusCode.TooManyRequests };
        await Assert.ThrowsAsync<CatalogueUnavailableException>(() => igdb.Plugin().GetGameAsync("1001", default));
    }

    [Fact]
    public async Task Without_credentials_it_says_what_to_add_and_asks_nothing()
    {
        var igdb = new FakeIgdb();
        var report = await new Igdb(new HttpClient(igdb), "", "", "https://igdb.test/v4", "https://twitch.test/oauth2/token").CheckHealthAsync(default);

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        Assert.Contains("client ID and secret", report.Message);
        Assert.Equal(0, igdb.Requests);
    }

    [Fact]
    public async Task Wrong_credentials_are_said_to_be_wrong()
    {
        var igdb = new FakeIgdb { TokenStatus = HttpStatusCode.BadRequest };
        var report = await igdb.Plugin().CheckHealthAsync(default);

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        Assert.Contains("didn't accept the client ID and secret", report.Message);
    }

    /// <summary>IGDB and Twitch's token endpoint, made up.</summary>
    private sealed class FakeIgdb : HttpMessageHandler
    {
        public List<string> Games { get; set; } = [];
        public List<string> Platforms { get; set; } = [];
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        public HttpStatusCode TokenStatus { get; init; } = HttpStatusCode.OK;
        public string? RefuseToken { get; init; }
        public int Tokens { get; private set; }
        public int Requests { get; private set; }
        public string? TokenBody { get; private set; }
        public Dictionary<string, List<string>> Bodies { get; } = [];
        public List<(string ClientId, string Authorization)> Headers { get; } = [];

        public Igdb Plugin() => new(new HttpClient(this), "id", "secret", "https://igdb.test/v4", "https://twitch.test/oauth2/token");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            if (request.RequestUri!.Host == "twitch.test")
            {
                Tokens++;
                TokenBody = body;
                return TokenStatus == HttpStatusCode.OK
                    ? Json($$"""{ "access_token": "token-{{Tokens}}", "expires_in": 5000000, "token_type": "bearer" }""")
                    : new HttpResponseMessage(TokenStatus) { Content = new StringContent("""{ "status": 400, "message": "invalid client secret" }""") };
            }

            var authorization = request.Headers.Authorization!.ToString();
            if (authorization == $"Bearer {RefuseToken}")
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            if (Status != HttpStatusCode.OK)
                return new HttpResponseMessage(Status);
            var endpoint = request.RequestUri.AbsolutePath["/v4/".Length..];
            (Bodies.TryGetValue(endpoint, out var bodies) ? bodies : Bodies[endpoint] = []).Add(body);
            Headers.Add((request.Headers.GetValues("Client-ID").Single(), authorization));
            return endpoint switch
            {
                "games" => Json("[" + string.Join(",", Games) + "]"),
                "platforms" => Json("[" + string.Join(",", Platforms) + "]"),
                "game_types" => Json("""[{ "id": 0, "type": "Main Game" }, { "id": 1, "type": "DLC" }, { "id": 9, "type": "Remaster" }]"""),
                "release_date_regions" => Json("""
                    [{ "id": 1, "region": "europe" }, { "id": 2, "region": "north_america" }, { "id": 5, "region": "japan" }, { "id": 8, "region": "worldwide" }]
                    """),
                "release_date_statuses" => Json("""[{ "id": 3, "name": "Cancelled" }, { "id": 6, "name": "Full Release" }]"""),
                "date_formats" => Json("""[{ "id": 0, "format": "YYYYMMMMDD" }, { "id": 1, "format": "YYYYMMMM" }, { "id": 2, "format": "YYYY" }, { "id": 7, "format": "TBD" }]"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
