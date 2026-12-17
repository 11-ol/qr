using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using QrCode.Tests.Cards;

namespace QrCode.Tests.Contact;

public class ContactTests
{
    private sealed class FakeVerifier(bool pass) : ITurnstileVerifier
    {
        public string? LastToken;
        public Task<bool> VerifyAsync(string token, string? ip, CancellationToken ct)
        {
            LastToken = token;
            return Task.FromResult(pass);
        }
    }

    private sealed class FakeSender : IContactSender
    {
        public List<ContactMessage> Sent = [];
        public Task SendAsync(ContactMessage m, CancellationToken ct) { Sent.Add(m); return Task.CompletedTask; }
    }

    private sealed record Setup(WebApplicationFactory<Program> App, FakeSender Sender, FakeVerifier Verifier, HttpClient Client) : IDisposable
    {
        public void Dispose() => App.Dispose();
    }

    private static Setup Start(bool humanPasses = true, params (string, string)[] extra)
    {
        var sender = new FakeSender();
        var verifier = new FakeVerifier(humanPasses);
        var app = CardsFactory.With([("Turnstile:SecretKey", "test-secret"), .. extra])
            .WithWebHostBuilder(b => b.ConfigureServices(s =>
            {
                s.AddSingleton<ITurnstileVerifier>(verifier);
                s.AddSingleton<IContactSender>(sender);
            }));
        return new Setup(app, sender, verifier, app.CreateClient());
    }

    private static object Good(string? name = "Pat Lee", string? email = "pat@example.com", string? message = "Can you help me with my website?",
        string? website = "", string? token = "good-token") =>
        new { name, email, message, website, token };

    [Fact]
    public async Task A_valid_message_is_sent_to_the_owner()
    {
        using var s = Start();
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good());

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var sent = Assert.Single(s.Sender.Sent);
        Assert.Equal("Pat Lee", sent.Name);
        Assert.Equal("pat@example.com", sent.Email);
        Assert.Equal("Can you help me with my website?", sent.Message);
        Assert.Equal("good-token", s.Verifier.LastToken);
    }

    [Fact]
    public async Task The_ticked_interests_reach_the_owner_as_labels_in_form_order()
    {
        using var s = Start();
        var body = new { name = "Pat Lee", email = "pat@example.com", message = "Hello", website = "", token = "good-token",
            interests = new[] { "security", "website", "WEBSITE", "made-up", "<b>x</b>" } };
        var r = await s.Client.PostAsJsonAsync("/api/contact", body);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var sent = Assert.Single(s.Sender.Sent);
        Assert.Equal(new[] { "A new website or a move off my current one", "Security and compliance readiness (like SOC 2)" }, sent.Interests!);
    }

    [Fact]
    public async Task A_message_with_no_interests_still_goes_through()
    {
        using var s = Start();
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good());

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Empty(Assert.Single(s.Sender.Sent).Interests!);
    }

    [Fact]
    public async Task A_failed_human_check_sends_nothing()
    {
        using var s = Start(humanPasses: false);
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good());

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Empty(s.Sender.Sent);
    }

    [Fact]
    public async Task A_missing_human_check_token_is_refused_without_asking_cloudflare()
    {
        using var s = Start();
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good(token: ""));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Null(s.Verifier.LastToken);
        Assert.Empty(s.Sender.Sent);
    }

    [Fact]
    public async Task A_filled_hidden_trap_field_looks_like_success_but_sends_nothing()
    {
        using var s = Start();
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good(website: "http://spam.example"));

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Empty(s.Sender.Sent);
    }

    [Theory]
    [InlineData("", "pat@example.com", "hello")]
    [InlineData("Pat", "not-an-email", "hello")]
    [InlineData("Pat", "", "hello")]
    [InlineData("Pat", "pat@example.com", "   ")]
    public async Task Missing_or_bad_fields_are_refused_with_a_reason(string name, string email, string message)
    {
        using var s = Start();
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good(name, email, message));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("error", await r.Content.ReadAsStringAsync());
        Assert.Empty(s.Sender.Sent);
    }

    [Fact]
    public async Task Line_breaks_in_the_name_cannot_inject_email_headers()
    {
        using var s = Start();
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good(name: "Pat\r\nBcc: victim@example.com"));

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var sent = Assert.Single(s.Sender.Sent);
        Assert.DoesNotContain('\r', sent.Name);
        Assert.DoesNotContain('\n', sent.Name);
    }

    [Fact]
    public async Task An_email_address_with_line_breaks_is_refused()
    {
        using var s = Start();
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good(email: "pat@example.com\r\nBcc: victim@example.com"));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Empty(s.Sender.Sent);
    }

    [Fact]
    public async Task Oversized_fields_are_refused()
    {
        using var s = Start();
        var longMessage = await s.Client.PostAsJsonAsync("/api/contact", Good(message: new string('x', 2001)));
        var longName = await s.Client.PostAsJsonAsync("/api/contact", Good(name: new string('n', 101)));

        Assert.Equal(HttpStatusCode.BadRequest, longMessage.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, longName.StatusCode);
        Assert.Empty(s.Sender.Sent);
    }

    [Fact]
    public async Task A_huge_request_body_is_refused_before_it_is_read()
    {
        using var s = Start();
        var r = await s.Client.PostAsJsonAsync("/api/contact", Good(message: new string('x', 50_000)));

        Assert.True(r.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge);
        Assert.Empty(s.Sender.Sent);
    }

    [Fact]
    public async Task Messages_are_limited_per_address()
    {
        using var s = Start(true, ("RateLimits:ContactPerHour", "2"));

        Assert.Equal(HttpStatusCode.OK, (await s.Client.PostAsJsonAsync("/api/contact", Good())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Client.PostAsJsonAsync("/api/contact", Good())).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await s.Client.PostAsJsonAsync("/api/contact", Good())).StatusCode);
        Assert.Equal(2, s.Sender.Sent.Count);
    }

    [Fact]
    public async Task Without_a_Turnstile_secret_the_form_stays_closed()
    {
        var sender = new FakeSender();
        using var app = CardsFactory.With().WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IContactSender>(sender)));
        var r = await app.CreateClient().PostAsJsonAsync("/api/contact", Good());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task The_site_key_is_published_for_the_page_to_use()
    {
        using var s = Start(true, ("Turnstile:SiteKey", "public-site-key"));
        var json = await s.Client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/contact/config");

        Assert.Equal("public-site-key", json.GetProperty("siteKey").GetString());
        Assert.DoesNotContain("test-secret", json.ToString());
    }
}
