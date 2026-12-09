using System.Net;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Plugins.XboxUnity;

namespace Romdex.Core.Tests;

/// <summary>The Xbox Unity catalogue plugin, against made-up answers shaped as Xbox Unity's are.</summary>
public sealed class XboxUnityTests
{
    private const string Halo = """
        {"Items":[{"TitleID":"4D5307E6","HBTitleID":"00000000","Name":"Halo 3","LinkEnabled":"1","TitleType":"360","Covers":"40","Updates":"2"}],
         "Count":1,"Pages":1,"Page":0}
        """;

    private const string HaloUpdates = """
        {"Type":1,"MediaIDS":[
          {"MediaID":"1B3DCDA5","Updates":[
            {"TitleUpdateID":"24171","Version":"3","hash":"951DC3FF0000000000000000000000000000ABCD","Size":"952","UploadDate":"2015-01-16 00:00:00","Name":"Halo 3"},
            {"TitleUpdateID":"24170","Version":"2","hash":"","Size":"900","UploadDate":"0000-00-00 00:00:00","Name":"Halo 3"}],"Count":2},
          {"MediaID":"6A1AE2C3","Updates":[
            {"TitleUpdateID":"24171","Version":"3","hash":"951DC3FF0000000000000000000000000000ABCD","Size":"952","UploadDate":"2015-01-16 00:00:00","Name":"Halo 3"}],"Count":1}]}
        """;

    [Fact]
    public void A_disc_s_serial_is_its_title_ID()
    {
        Assert.Equal("4D5307E6", XboxUnity.FromSerial("MS-2022"));
        Assert.Equal("4D5307E6", XboxUnity.FromSerial("MS2022"));
        Assert.Equal("4541080F", XboxUnity.FromSerial("EA-2063"));
        Assert.Null(XboxUnity.FromSerial("BLUS30001"));
        Assert.Null(XboxUnity.FromSerial("MS-99999"));
        Assert.Equal("4D5307E6", XboxUnity.TitleId("4d5307e6"));
    }

    [Fact]
    public async Task A_game_is_found_by_its_serial_and_its_updates_are_one_for_each_version()
    {
        var fake = new FakeUnity();
        var plugin = new XboxUnity(new HttpClient(fake), "https://unity.test/Lib");

        var game = Assert.Single(await plugin.FindBySerialAsync("MS2022", default));
        Assert.Equal(("4D5307E6", "Halo 3"), (game.Id, game.Name));

        var updates = await plugin.ListAddOnsAsync("4D5307E6", default);
        Assert.Equal(["v2", "v3"], updates.Select(u => u.Version));
        Assert.All(updates, u => Assert.Equal((CatalogueGameKind.Update, "4D5307E6"), (u.Kind, u.ParentId)));
        var latest = updates[1];
        // One for each version, with a file for each disc it's made for.
        Assert.Equal("4D5307E6:v3", latest.Id);
        Assert.Equal("2015-01-16", latest.Releases.Single().Date);
        Assert.Equal(2, latest.Files!.Count);
        var file = latest.Files[0];
        Assert.Equal((952L * 1024, "951dc3ff0000000000000000000000000000abcd"), (file.Size!.Value, file.Hashes!["sha1"]));
        Assert.Null(updates[0].Files!.Single().Hashes);
        Assert.Null(updates[0].Releases.Single().Date);
        // A title it doesn't know, and one with no updates.
        Assert.Empty(await plugin.FindBySerialAsync("MS-0001", default));
        Assert.Equal(1, fake.Searches);
    }

    private sealed class FakeUnity : HttpMessageHandler
    {
        public int Searches;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var query = uri.Query;
            string body;
            if (uri.AbsolutePath.EndsWith("/TitleList.php", StringComparison.Ordinal))
            {
                if (query.Contains("search=4D5307E6", StringComparison.Ordinal))
                    Searches++;
                body = query.Contains("search=4D5307E6", StringComparison.Ordinal) ? Halo : """{"Items":[],"Count":0,"Pages":0}""";
            }
            else if (uri.AbsolutePath.EndsWith("/TitleUpdateInfo.php", StringComparison.Ordinal))
                body = query.Contains("titleid=4D5307E6", StringComparison.Ordinal) ? HaloUpdates : """{"Type":2,"Updates":[]}""";
            else
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
