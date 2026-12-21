using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>An access token on an alert destination: sent as a Bearer header, kept out of every answer, and never carried to another server.</summary>
[Collection("Endpoints")]
public class DestinationTokenTests
{
    private const string Token = "tk_abc123XYZ";

    /// <summary>Records each request's host and Authorization header, and answers with a status of the test's choosing.</summary>
    private sealed class Recorder(Func<string, HttpStatusCode>? answer = null) : IHttpClientFactory
    {
        public readonly List<(string Host, string? Auth)> Sent = new();
        public HttpClient CreateClient(string name) => new(new Handler(this));
        public List<(string Host, string? Auth)> Seen() { lock (Sent) return Sent.OrderBy(x => x.Host).ToList(); }
        private sealed class Handler(Recorder owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                lock (owner.Sent) owner.Sent.Add((request.RequestUri!.Host, request.Headers.Authorization?.ToString()));
                return Task.FromResult(new HttpResponseMessage(owner.AnswerFor(request.RequestUri!.Host)));
            }
        }
        private HttpStatusCode AnswerFor(string host) => answer?.Invoke(host) ?? HttpStatusCode.NoContent;
    }

    private static (WebApplicationFactory<Program> Host, HostStore Store, ScannerService Scanner, Recorder Http) Start(BamfApp app, Func<string, HttpStatusCode>? answer = null)
    {
        var http = new Recorder(answer);
        var host = app.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IHttpClientFactory>(http)));
        var store = host.Services.GetRequiredService<HostStore>();
        store.SetSetting("webhookUrl", "https://main.example/topic");
        return (host, store, host.Services.GetRequiredService<ScannerService>(), http);
    }

    private static ScannerService.DestinationInput Dest(string? id, string url, string format = "ntfy", string? token = null, bool clear = false) =>
        new(id, "Phone", url, format, new List<string> { "status" }, null, null, token, clear);

    private static ScannerService.Destination Saved(ScannerService scanner) => scanner.ExtraDestinations.Single();

    // ---------- sending ----------

    [Fact]
    public async Task Every_alert_carries_the_destinations_own_token_as_a_Bearer_header_and_none_without_one()
    {
        using var app = new BamfApp();
        var (host, _, scanner, http) = Start(app);
        using var _ = host;
        scanner.SetWebhookToken("main-token");
        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(null, "https://phone.example/topic", token: Token), Dest(null, "https://plain.example/hook", "json") }));

        await scanner.SendGenericAlert("The NAS is down", "It stopped answering.", "status", default);

        Assert.Equal(new (string, string?)[]
        {
            ("main.example", "Bearer main-token"),
            ("phone.example", "Bearer " + Token),
            ("plain.example", null),
        }, http.Seen());
    }

    [Fact]
    public async Task With_no_token_saved_nothing_changes_and_an_auth_in_the_address_still_works()
    {
        using var app = new BamfApp();
        var (host, store, scanner, http) = Start(app);
        using var _ = host;
        store.SetSetting("webhookUrl", "https://ntfy.example/topic?auth=SECRET");
        await scanner.SendGenericAlert("Hello", "x", "status", default);
        Assert.Equal(new (string, string?)[] { ("ntfy.example", null) }, http.Seen());
        Assert.Null(scanner.WebhookToken);
    }

    [Fact]
    public async Task A_retry_sends_the_token_too_including_one_added_after_the_alert_first_failed()
    {
        using var app = new BamfApp();
        var calls = 0;
        var (host, _, scanner, http) = Start(app, _ => Interlocked.Increment(ref calls) == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.NoContent);
        using var _ = host;
        await scanner.SendGenericAlert("The NAS is down", "x", "status", default);
        Assert.Equal(1, scanner.RetryQueued);
        Assert.Null(http.Seen().Single().Auth);

        scanner.SetWebhookToken(Token);     // the user fixed it while the alert was waiting
        Assert.Equal(1, await scanner.RetryFailedAlerts(default, DateTime.UtcNow.AddMinutes(2)));
        Assert.Equal("Bearer " + Token, http.Seen().Last().Auth);
    }

    [Fact]
    public async Task A_refusal_says_to_add_a_token_when_there_is_none_and_to_check_it_when_there_is_one()
    {
        using var app = new BamfApp();
        var (host, _, scanner, _) = Start(app, _ => HttpStatusCode.Unauthorized);
        using var _ = host;
        var without = await scanner.SendTestNotification(default);
        Assert.Contains("refused it (HTTP 401)", without);
        Assert.Contains("may need an access token", without);

        scanner.SetWebhookToken(Token);
        var with = await scanner.SendTestNotification(default);
        Assert.Contains("refused it (HTTP 401)", with);
        Assert.Contains("Check the access token", with);
        Assert.DoesNotContain(Token, with);
    }

    [Fact]
    public async Task Other_failures_keep_their_plain_message()
    {
        using var app = new BamfApp();
        var (host, _, scanner, _) = Start(app, _ => HttpStatusCode.BadGateway);
        using var _ = host;
        Assert.Equal("Main webhook answered HTTP 502.", await scanner.SendTestNotification(default));
    }

    // ---------- saving ----------

    [Fact]
    public void A_blank_token_keeps_the_saved_one_a_new_one_replaces_it_and_clear_removes_it()
    {
        using var app = new BamfApp();
        var (host, _, scanner, _) = Start(app);
        using var _ = host;
        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(null, "https://phone.example/topic", token: Token) }));
        var id = Saved(scanner).Id;

        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(id, "", token: "") }));
        Assert.Equal(Token, Saved(scanner).Token);

        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(id, "", token: "  new-token  ") }));
        Assert.Equal("new-token", Saved(scanner).Token);

        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(id, "", clear: true) }));
        Assert.Null(Saved(scanner).Token);
    }

    [Fact]
    public void A_token_follows_an_address_on_the_same_server_but_never_to_another_one()
    {
        using var app = new BamfApp();
        var (host, _, scanner, _) = Start(app);
        using var _ = host;
        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(null, "https://phone.example/topic", token: Token) }));
        var id = Saved(scanner).Id;

        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(id, "https://PHONE.example/other-topic") }));      // same server, new path
        Assert.Equal(Token, Saved(scanner).Token);

        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(id, "http://phone.example/other-topic") }));       // plain http: not the same server
        Assert.Null(Saved(scanner).Token);

        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(id, "https://phone.example/t", token: Token) }));
        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(id, "https://elsewhere.example/t") }));            // another server
        Assert.Null(Saved(scanner).Token);

        // ... unless the user gives one for the new address.
        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(id, "https://third.example/t", token: "third-token") }));
        Assert.Equal("third-token", Saved(scanner).Token);
    }

    [Theory]
    [InlineData("has a space")]
    [InlineData("tab\there")]
    [InlineData("naïve")]
    public void A_token_with_spaces_or_special_characters_is_refused_in_plain_words(string token)
    {
        using var app = new BamfApp();
        var (host, _, scanner, _) = Start(app);
        using var _ = host;
        var error = scanner.SaveExtraDestinations(new[] { Dest(null, "https://phone.example/topic", token: token) });
        Assert.NotNull(error);
        Assert.Contains("no spaces or special characters", error);
        Assert.Empty(scanner.ExtraDestinations);
    }

    [Fact]
    public void A_token_longer_than_five_hundred_characters_is_refused()
    {
        using var app = new BamfApp();
        var (host, _, scanner, _) = Start(app);
        using var _ = host;
        Assert.Contains("implausibly long", scanner.SaveExtraDestinations(new[] { Dest(null, "https://phone.example/topic", token: new string('a', 501)) }));
        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(null, "https://phone.example/topic", token: new string('a', 500)) }));
    }

    [Fact]
    public void Email_keeps_no_token_and_a_destination_saved_before_tokens_existed_still_loads()
    {
        using var app = new BamfApp();
        var (host, store, scanner, _) = Start(app);
        using var _ = host;
        Assert.Null(scanner.SaveExtraDestinations(new[] { Dest(null, EmailTarget.Build("smtp.example.com", 587, true, "u", "p", "bamf@example.com", new[] { "me@example.com" }), "email", token: Token) }));
        Assert.Null(Saved(scanner).Token);

        store.SetSetting("alertDestinations", "[{\"Id\":\"old\",\"Name\":\"Old\",\"Url\":\"https://old.example/hook\",\"Format\":\"json\",\"Kinds\":[\"status\"]}]");
        var old = Saved(scanner);
        Assert.Equal("old", old.Id);
        Assert.Null(old.Token);
    }

    // ---------- the API ----------

    [Fact]
    public async Task The_main_webhooks_token_is_saved_and_cleared_through_the_API_and_never_comes_back()
    {
        using var app = new BamfApp();
        var (host, store, scanner, _) = Start(app);
        using var _ = host;
        var client = host.CreateClient();

        var saved = await client.PostAsJsonAsync("/api/settings/webhooktoken", new { token = " " + Token + " " });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Token, body);
        Assert.True(JsonDocument.Parse(body).RootElement.GetProperty("hasToken").GetBoolean());
        Assert.Equal(Token, scanner.WebhookToken);

        foreach (var path in new[] { "/api/settings", "/api/hosts" })
        {
            var text = await client.GetStringAsync(path);
            Assert.DoesNotContain(Token, text);
            Assert.Contains("\"webhookHasToken\":true", text);
        }
        Assert.DoesNotContain("webhookToken", store.ExportSettings("2.67.0").ToJsonString());
        Assert.DoesNotContain(Token, store.ExportSettings("2.67.0").ToJsonString());

        var cleared = await client.PostAsJsonAsync("/api/settings/webhooktoken", new { clear = true });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(scanner.WebhookToken);
        Assert.Contains("\"webhookHasToken\":false", await client.GetStringAsync("/api/settings"));
    }

    [Fact]
    public async Task The_API_asks_for_a_webhook_first_a_token_and_a_valid_one()
    {
        using var app = new BamfApp();
        var (host, store, _, _) = Start(app);
        using var _ = host;
        var client = host.CreateClient();

        var empty = await client.PostAsJsonAsync("/api/settings/webhooktoken", new { token = "" });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("Paste the access token", await empty.Content.ReadAsStringAsync());

        var spaced = await client.PostAsJsonAsync("/api/settings/webhooktoken", new { token = "two words" });
        Assert.Equal(HttpStatusCode.BadRequest, spaced.StatusCode);
        Assert.Contains("no spaces or special characters", await spaced.Content.ReadAsStringAsync());

        store.SetSetting("webhookUrl", "");
        var none = await client.PostAsJsonAsync("/api/settings/webhooktoken", new { token = Token });
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Contains("Save a webhook URL first", await none.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_token_goes_when_the_webhook_is_removed_or_moved_to_another_server_and_stays_for_a_new_path_on_the_same_one()
    {
        using var app = new BamfApp();
        var (host, _, scanner, _) = Start(app);
        using var _ = host;
        var client = host.CreateClient();
        scanner.SetWebhookToken(Token);

        var samePlace = await (await client.PostAsJsonAsync("/api/settings/webhook", new { url = "https://main.example/another", format = "ntfy" })).Content.ReadAsStringAsync();
        Assert.Equal(Token, scanner.WebhookToken);
        Assert.False(JsonDocument.Parse(samePlace).RootElement.GetProperty("tokenDropped").GetBoolean());

        var moved = await (await client.PostAsJsonAsync("/api/settings/webhook", new { url = "https://elsewhere.example/topic", format = "ntfy" })).Content.ReadAsStringAsync();
        Assert.Null(scanner.WebhookToken);
        Assert.True(JsonDocument.Parse(moved).RootElement.GetProperty("tokenDropped").GetBoolean());

        scanner.SetWebhookToken(Token);
        await client.PostAsJsonAsync("/api/settings/webhook", new { url = "", format = "auto" });
        Assert.Null(scanner.WebhookToken);
    }

    [Fact]
    public async Task The_destinations_list_says_whether_a_token_is_saved_and_never_what_it_is()
    {
        using var app = new BamfApp();
        var (host, _, _, _) = Start(app);
        using var _ = host;
        var client = host.CreateClient();

        var post = await client.PostAsJsonAsync("/api/settings/destinations", new
        {
            destinations = new[] { new { name = "Phone", url = "https://phone.example/topic", format = "ntfy", kinds = new[] { "status" }, token = Token } },
        });
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        var text = await post.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Token, text);
        Assert.True(JsonDocument.Parse(text).RootElement.GetProperty("destinations")[0].GetProperty("hasToken").GetBoolean());
        Assert.DoesNotContain(Token, await client.GetStringAsync("/api/settings"));
        Assert.DoesNotContain(Token, await client.GetStringAsync("/api/hosts"));
    }
}
