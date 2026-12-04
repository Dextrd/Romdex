using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Romdex.Client;
using Romdex.Core.Access;
using Romdex.Core.Data;
using Romdex.Core.Events;
using Romdex.Core.Tests.Support;

namespace Romdex.Core.Tests;

/// <summary>Signing in, users and their permissions, API keys and their scopes, and webhooks.</summary>
public sealed class AccessTests : IDisposable
{
    /// <summary>Stands in for the caller's address, which the test server doesn't have.</summary>
    private const string RemoteHeader = "X-Test-Remote";

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), "romdex-tests", Guid.NewGuid().ToString("N"));
    private readonly WebApplicationFactory<Program> _factory;
    private readonly WebhookReceiver _receiver = new();

    public AccessTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseSetting("Romdex:DataPath", _dataPath).UseSetting("Romdex:ScheduledTasks", "false")
            .ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new RemoteAddress());
                services.AddHttpClient(WebhookSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _receiver);
            }));
    }

    public void Dispose()
    {
        _factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dataPath))
            Directory.Delete(_dataPath, recursive: true);
    }

    [Fact]
    public async Task Before_setup_only_open_endpoints_answer()
    {
        var http = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("api/v1/version")).StatusCode);
        var status = await http.GetFromJsonAsync<AuthStatus>("api/v1/auth/status", RomdexJson.Options);
        Assert.False(status!.SetUp);
        Assert.False(status.LetIn);

        var refused = await http.GetAsync("api/v1/tasks");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("setup-required", (await Problem(refused)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Setup_happens_once_and_then_the_admin_signs_in()
    {
        var admin = _factory.CreateSignedInClient();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("api/v1/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("api/v1/auth/setup", new SetUpLogin("someone", "another password"))).StatusCode);

        var other = _factory.CreateClient();
        var refused = await other.GetAsync("api/v1/tasks");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("sign-in-required", (await Problem(refused)).GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await other.PostAsJsonAsync("api/v1/auth/login", new SignIn(SignedIn.Username, "wrong password"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await other.PostAsJsonAsync("api/v1/auth/login", new SignIn("ADMIN", SignedIn.Password))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("api/v1/tasks")).StatusCode);

        await other.PostAsync("api/v1/auth/logout", null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("api/v1/tasks")).StatusCode);
    }

    [Fact]
    public async Task Too_many_wrong_passwords_have_to_wait()
    {
        _factory.CreateSignedInClient();
        var http = _factory.CreateClient();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await http.PostAsJsonAsync("api/v1/auth/login", new SignIn(SignedIn.Username, "wrong password"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await http.PostAsJsonAsync("api/v1/auth/login", new SignIn(SignedIn.Username, SignedIn.Password))).StatusCode);
    }

    [Fact]
    public async Task A_new_password_signs_out_other_sessions_but_not_this_one()
    {
        var first = new RomdexClient(_factory.CreateSignedInClient());
        var secondHttp = _factory.CreateSignedInClient();

        await first.UpdateLoginAsync(new UpdateLogin(SignedIn.Password, NewPassword: "a brand new password"));

        Assert.NotNull(await first.ListTasksAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await secondHttp.GetAsync("api/v1/tasks")).StatusCode);
        var wrong = await Assert.ThrowsAsync<RomdexApiException>(() => first.UpdateLoginAsync(new UpdateLogin("not it", "renamed")));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
    }

    [Fact]
    public async Task Keys_do_what_their_scopes_allow()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        var reader = await admin.CreateApiKeyAsync(new CreateApiKey("Reader app", [Scopes.Read]));
        var requester = await admin.CreateApiKeyAsync(new CreateApiKey("Scanner app", [Scopes.Read, Scopes.Scan]));
        Assert.StartsWith("rdx_", reader.Key);
        Assert.StartsWith(reader.Info.Prefix, reader.Key);

        var app = _factory.CreateClient();
        app.DefaultRequestHeaders.Add(AccessService.KeyHeader, reader.Key);
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("api/v1/tasks")).StatusCode);

        var refused = await app.PostAsync($"api/v1/tasks/{Guid.NewGuid()}/cancel", null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var problem = await Problem(refused);
        Assert.Equal("scope-required", problem.GetProperty("code").GetString());
        Assert.Equal("scan", problem.GetProperty("scope").GetString());

        // Settings, plugins and keys are for the admin, even to read.
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("api/v1/settings/log")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("api/v1/plugins")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("api/v1/keys")).StatusCode);

        // Past the scope check: there's no such task.
        using var other = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsync($"api/v1/tasks/{Guid.NewGuid()}/cancel?apikey={requester.Key}", null))
            .StatusCode);

        await admin.RevokeApiKeyAsync(reader.Info.Id);
        var revoked = await app.GetAsync("api/v1/tasks");
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.Equal("invalid-key", (await Problem(revoked)).GetProperty("code").GetString());
        Assert.Equal(["Scanner app"], (await admin.ListApiKeysAsync()).Select(k => k.Name));
    }

    [Fact]
    public async Task Bad_key_requests_are_refused()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        var error = await Assert.ThrowsAsync<RomdexApiException>(() => admin.CreateApiKeyAsync(new CreateApiKey("App", ["everything"])));
        Assert.Equal(HttpStatusCode.BadRequest, error.Status);
        error = await Assert.ThrowsAsync<RomdexApiException>(() => admin.CreateApiKeyAsync(new CreateApiKey(" ", [Scopes.Read])));
        Assert.Equal(HttpStatusCode.BadRequest, error.Status);
    }

    [Fact]
    public async Task Everyone_signs_in_even_on_the_local_network()
    {
        _factory.CreateSignedInClient();
        foreach (var address in new[] { "192.168.1.20", "10.0.0.4", "::1" })
        {
            using var http = _factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/tasks");
            request.Headers.Add(RemoteHeader, address);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(request)).StatusCode);
        }
    }

    [Fact]
    public async Task Remember_me_keeps_the_session_after_the_browser_closes()
    {
        _factory.CreateSignedInClient();
        async Task<string> CookieAsync(bool remember)
        {
            using var http = _factory.CreateClient();
            var response = await http.PostAsJsonAsync("api/v1/auth/login", new SignIn(SignedIn.Username, SignedIn.Password, remember));
            response.EnsureSuccessStatusCode();
            return Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(AccessMiddleware.SessionCookie));
        }

        Assert.Contains("expires=", await CookieAsync(remember: true));
        Assert.DoesNotContain("expires=", await CookieAsync(remember: false));
    }

    [Fact]
    public async Task A_user_may_do_only_what_they_were_given()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        var player = await admin.CreateUserAsync(new CreateUser("Player", "playing password", [Scopes.Read, Scopes.Play]));
        Assert.False(player.IsAdmin);

        var http = await SignInAsync("player", "playing password");
        var status = await http.GetFromJsonAsync<AuthStatus>("api/v1/auth/status", RomdexJson.Options);
        Assert.Equal("Player", status!.Username);
        Assert.Equal(player.Id, status.UserId);
        Assert.True(status.May(UserPermissions.Play));
        Assert.False(status.May(UserPermissions.Scan));

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("api/v1/tasks")).StatusCode);
        var refused = await http.PostAsync($"api/v1/tasks/{Guid.NewGuid()}/cancel", null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("scan", (await Problem(refused)).GetProperty("scope").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("api/v1/settings/log")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsync($"api/v1/tasks/{Guid.NewGuid()}/cancel", null)).StatusCode);

        // Given more, they may do more at once, without signing in again.
        await admin.UpdateUserAsync(player.Id, new UpdateUser(Permissions: [Scopes.Read, Scopes.Play, Scopes.Settings]));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("api/v1/settings/log")).StatusCode);

        // Removed, they're signed out.
        await admin.RemoveUserAsync(player.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("api/v1/tasks")).StatusCode);
    }

    [Fact]
    public async Task Nobody_gives_what_they_dont_have_and_only_the_admin_changes_the_admin()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        var adminId = (await admin.ListUsersAsync()).Single(u => u.IsAdmin).Id;
        var managerInfo = await admin.CreateUserAsync(new CreateUser("manager", "managing password", [Scopes.Read, Scopes.Users]));
        var manager = new RomdexClient(await SignInAsync("manager", "managing password"));

        var guest = await manager.CreateUserAsync(new CreateUser("guest", "a guest password", [Scopes.Read]));
        var beyond = await Assert.ThrowsAsync<RomdexApiException>(() => manager.CreateUserAsync(new CreateUser("curator", "a curator password", [Scopes.Read, Scopes.Scan])));
        Assert.Equal(HttpStatusCode.Forbidden, beyond.Status);
        beyond = await Assert.ThrowsAsync<RomdexApiException>(() => manager.UpdateUserAsync(guest.Id, new UpdateUser(Permissions: [Scopes.Settings])));
        Assert.Equal(HttpStatusCode.Forbidden, beyond.Status);

        var notAdmin = await Assert.ThrowsAsync<RomdexApiException>(() => manager.UpdateUserAsync(adminId, new UpdateUser(Password: "taken over now")));
        Assert.Equal(HttpStatusCode.Forbidden, notAdmin.Status);
        var conflict = await Assert.ThrowsAsync<RomdexApiException>(() => manager.RemoveUserAsync(adminId));
        Assert.Equal(HttpStatusCode.Conflict, conflict.Status);
        conflict = await Assert.ThrowsAsync<RomdexApiException>(() => manager.RemoveUserAsync(managerInfo.Id));
        Assert.Equal(HttpStatusCode.Conflict, conflict.Status);

        var taken = await Assert.ThrowsAsync<RomdexApiException>(() => manager.CreateUserAsync(new CreateUser("GUEST", "another password", [Scopes.Read])));
        Assert.Equal(HttpStatusCode.BadRequest, taken.Status);
        await manager.RemoveUserAsync(guest.Id);
        Assert.Equal(["admin", "manager"], (await admin.ListUsersAsync()).Select(u => u.Username).Order());
    }

    [Fact]
    public async Task Keys_can_do_no_more_than_their_owner()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        var owner = await admin.CreateUserAsync(new CreateUser("maker", "making password", [Scopes.Read, Scopes.Keys]));
        var maker = new RomdexClient(await SignInAsync("maker", "making password"));

        var beyond = await Assert.ThrowsAsync<RomdexApiException>(() => maker.CreateApiKeyAsync(new CreateApiKey("Scanner", [Scopes.Scan])));
        Assert.Equal(HttpStatusCode.Forbidden, beyond.Status);
        // Admin on a key is everything its owner may.
        var everything = await maker.CreateApiKeyAsync(new CreateApiKey("Everything", [Scopes.Admin]));
        Assert.Equal("maker", everything.Info.Owner);

        var app = _factory.CreateClient();
        app.DefaultRequestHeaders.Add(AccessService.KeyHeader, everything.Key);
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("api/v1/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await app.PostAsync($"api/v1/tasks/{Guid.NewGuid()}/cancel", null)).StatusCode);

        // The owner given more, the key may do more; the admin sees every key, others only their own.
        await admin.UpdateUserAsync(owner.Id, new UpdateUser(Permissions: [Scopes.Read, Scopes.Keys, Scopes.Scan]));
        Assert.Equal(HttpStatusCode.NotFound,
            (await app.PostAsync($"api/v1/tasks/{Guid.NewGuid()}/cancel", null)).StatusCode);
        await admin.CreateApiKeyAsync(new CreateApiKey("Admin's own", [Scopes.Read]));
        Assert.Equal(["Everything"], (await maker.ListApiKeysAsync()).Select(k => k.Name));
        Assert.Equal(2, (await admin.ListApiKeysAsync()).Count);

        // Their keys go with them.
        await admin.RemoveUserAsync(owner.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("api/v1/tasks")).StatusCode);
    }

    [Fact]
    public async Task Everyone_makes_their_own_keys_and_the_admin_can_revoke_anyones()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        // Browse only: no Webhooks, yet their own keys are theirs to make.
        await admin.CreateUserAsync(new CreateUser("player", "playing password", [Scopes.Read, Scopes.Play]));
        var player = new RomdexClient(await SignInAsync("player", "playing password"));
        var made = await player.CreateApiKeyAsync(new CreateApiKey("Handheld", [Scopes.Read]));
        Assert.Equal(["Handheld"], (await player.ListApiKeysAsync()).Select(k => k.Name));

        // A key without Webhooks can't make or list keys; one with it can, as far as its owner may.
        var app = _factory.CreateClient();
        app.DefaultRequestHeaders.Add(AccessService.KeyHeader, made.Key);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("api/v1/keys")).StatusCode);
        var keyMaker = await admin.CreateApiKeyAsync(new CreateApiKey("Key maker", [Scopes.Read, Scopes.Keys]));
        var withKeys = _factory.CreateClient();
        withKeys.DefaultRequestHeaders.Add(AccessService.KeyHeader, keyMaker.Key);
        Assert.Equal(2, (await new RomdexClient(withKeys).ListApiKeysAsync()).Count);

        // Nobody else's are theirs to revoke; the admin may revoke anyone's.
        var adminsOwn = (await admin.ListApiKeysAsync()).Single(k => k.Name == "Key maker");
        var notTheirs = await Assert.ThrowsAsync<RomdexApiException>(() => player.RevokeApiKeyAsync(adminsOwn.Id));
        Assert.Equal(HttpStatusCode.NotFound, notTheirs.Status);
        await admin.RevokeApiKeyAsync(made.Info.Id);
        Assert.Empty(await player.ListApiKeysAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("api/v1/tasks")).StatusCode);
    }

    [Fact]
    public async Task Each_user_stars_and_rates_games_of_their_own()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        var game = Guid.NewGuid();
        // There's no such game.
        Assert.Equal(HttpStatusCode.NotFound, (await Assert.ThrowsAsync<RomdexApiException>(() => admin.SetMarkAsync(MarkKind.Edition, game, new SetMark(true)))).Status);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            var platform = new Platform { Key = "GB", Name = "Game Boy" };
            var made = new Game { Scheme = "local", SourceId = "star-fox-hunt", Name = "Star Fox Hunt" };
            db.AddRange(platform, made, new Edition { Id = game, GameId = made.Id, PlatformId = platform.Id });
            await db.SaveChangesAsync();
        }

        var starred = await admin.SetMarkAsync(MarkKind.Edition, game, new SetMark(Starred: true));
        Assert.NotNull(starred!.StarredAt);
        var rated = await admin.SetMarkAsync(MarkKind.Edition, game, new SetMark(Rating: 4));
        Assert.Equal((4, starred.StarredAt), (rated!.Rating, rated.StarredAt));
        var tooMany = await Assert.ThrowsAsync<RomdexApiException>(() => admin.SetMarkAsync(MarkKind.Edition, game, new SetMark(Rating: 6)));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.Status);

        // Someone else's are their own.
        await admin.CreateUserAsync(new CreateUser("rater", "rating password", [Scopes.Read]));
        var rater = new RomdexClient(await SignInAsync("rater", "rating password"));
        Assert.Empty(await rater.ListMarksAsync());
        Assert.Equal(game, Assert.Single(await admin.ListMarksAsync()).Id);

        // Unstarred and unrated, it has no mark.
        await admin.SetMarkAsync(MarkKind.Edition, game, new SetMark(Starred: false));
        Assert.Null(await admin.SetMarkAsync(MarkKind.Edition, game, new SetMark(Rating: 0)));
        Assert.Empty(await admin.ListMarksAsync());
    }

    [Fact]
    public async Task Each_user_keeps_their_own_appearance()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        Assert.Equal(new Appearance(ThemeColor.Blue, ThemeMode.Auto), (await admin.GetAuthStatusAsync()).Appearance);

        await admin.SetAppearanceAsync(new Appearance(ThemeColor.Green, ThemeMode.Black, HighContrast: true));
        Assert.Equal(new Appearance(ThemeColor.Green, ThemeMode.Black, true), (await admin.GetAuthStatusAsync()).Appearance);

        // Someone who may do nothing else may still choose how it looks to them.
        await admin.CreateUserAsync(new CreateUser("nobody", "nobody's password", []));
        var nobody = new RomdexClient(await SignInAsync("nobody", "nobody's password"));
        Assert.Equal(ThemeColor.Blue, (await nobody.GetAuthStatusAsync()).Appearance!.Color);
        await nobody.SetAppearanceAsync(new Appearance(ThemeColor.Pink, ThemeMode.Light));
        Assert.Equal(ThemeColor.Pink, (await nobody.GetAuthStatusAsync()).Appearance!.Color);
        Assert.Equal(ThemeColor.Green, (await admin.GetAuthStatusAsync()).Appearance!.Color);

        // Keys don't have an appearance.
        var key = await admin.CreateApiKeyAsync(new CreateApiKey("App", [Scopes.Admin]));
        var app = _factory.CreateClient();
        app.DefaultRequestHeaders.Add(AccessService.KeyHeader, key.Key);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await app.PutAsJsonAsync("api/v1/auth/appearance", new Appearance(), RomdexJson.Options)).StatusCode);
    }

    [Fact]
    public async Task Webhooks_get_signed_events_they_asked_for()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        var webhook = await admin.CreateWebhookAsync(new SaveWebhook("Failures", "http://receiver.test/hook", [EventTypes.TaskFailed]));
        Assert.StartsWith("whsec_", webhook.Secret);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            db.BackgroundTasks.Add(new BackgroundTask { Kind = "dat-refresh", Status = BackgroundTaskStatus.Failed, FinishedAt = DateTime.UtcNow, Error = "Gone" });
            db.BackgroundTasks.Add(new BackgroundTask { Kind = "library-scan", Status = BackgroundTaskStatus.Succeeded, FinishedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var sent = await _receiver.WaitAsync(1);
        // The other task finished too, but this webhook only wants failures.
        await Task.Delay(500);
        Assert.Single(_receiver.Received);
        var (headers, body) = sent[0];
        Assert.Equal(EventTypes.TaskFailed, headers[WebhookSender.EventHeader]);
        var @event = JsonSerializer.Deserialize<RomdexEvent>(body, RomdexJson.Options)!;
        Assert.Equal(EventTypes.TaskFailed, @event.Type);
        Assert.Equal("dat-refresh", @event.DataAs<TaskEventData>()!.Task.Kind);

        var signature = headers[WebhookSender.SignatureHeader].Split(',').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal(WebhookSender.Sign(webhook.Secret, long.Parse(signature["t"]), body), signature["v1"]);

        var deliveries = await admin.ListWebhookDeliveriesAsync(webhook.Id);
        Assert.Equal(WebhookDeliveryState.Delivered, Assert.Single(deliveries).State);
    }

    [Fact]
    public async Task A_failed_delivery_is_tried_again_later()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        _receiver.Status = HttpStatusCode.InternalServerError;
        var webhook = await admin.CreateWebhookAsync(new SaveWebhook("Everything", "http://receiver.test/hook"));

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            db.BackgroundTasks.Add(new BackgroundTask { Kind = "library-scan", Status = BackgroundTaskStatus.Succeeded, FinishedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var sent = await _receiver.WaitAsync(1);
        var @event = JsonSerializer.Deserialize<RomdexEvent>(sent[0].Body, RomdexJson.Options)!;
        Assert.Equal(EventTypes.TaskCompleted, @event.Type);
        Assert.Equal("library-scan", @event.DataAs<TaskEventData>()!.Task.Kind);

        WebhookDeliveryInfo delivery;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        do
        {
            delivery = Assert.Single(await admin.ListWebhookDeliveriesAsync(webhook.Id));
        } while (delivery.Attempts == 0 && DateTime.UtcNow < deadline && await Delay());
        Assert.Equal(WebhookDeliveryState.Pending, delivery.State);
        Assert.Equal(1, delivery.Attempts);
        Assert.Equal(500, delivery.ResponseStatus);
        Assert.True(delivery.NextAttemptAt > DateTime.UtcNow.AddSeconds(20));
    }

    [Fact]
    public async Task Testing_a_webhook_sends_a_ping_now()
    {
        var admin = new RomdexClient(_factory.CreateSignedInClient());
        var webhook = await admin.CreateWebhookAsync(new SaveWebhook("Test", "http://receiver.test/hook"));
        var delivery = await admin.TestWebhookAsync(webhook.Id);
        Assert.Equal(WebhookDeliveryState.Delivered, delivery.State);
        Assert.Equal(EventTypes.Ping, Assert.Single(_receiver.Received).Headers[WebhookSender.EventHeader]);

        var invalid = await Assert.ThrowsAsync<RomdexApiException>(() => admin.CreateWebhookAsync(new SaveWebhook("Bad", "not a url", ["nothing"])));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.Status);
    }

    [Fact]
    public async Task The_api_reference_is_open_and_says_what_each_operation_needs()
    {
        var http = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("api/docs")).StatusCode);
        var spec = await http.GetStringAsync("openapi/v1.json");
        Assert.Contains("\"X-Api-Key\"", spec);
        Assert.Contains("Needs the `scan` scope.", spec);
        Assert.Contains("Open to anyone: no key needed.", spec);
    }

    private async Task<HttpClient> SignInAsync(string username, string password)
    {
        var http = _factory.CreateClient();
        (await http.PostAsJsonAsync("api/v1/auth/login", new SignIn(username, password))).EnsureSuccessStatusCode();
        return http;
    }

    private static async Task<bool> Delay()
    {
        await Task.Delay(100);
        return true;
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private sealed class RemoteAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, then) =>
            {
                if (http.Request.Headers.TryGetValue(RemoteHeader, out var address))
                {
                    http.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
                    http.Request.Headers.Remove(RemoteHeader);
                }
                return then(http);
            });
            next(app);
        };
    }
}
