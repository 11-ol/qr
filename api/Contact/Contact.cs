using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using Azure;
using Azure.Communication.Email;
using Azure.Identity;
using Microsoft.AspNetCore.Http.HttpResults;

public record ContactInput(string? Name, string? Email, string? Message, string? Website, string? Token, string[]? Interests = null);

/// <summary>A checked message. Interests holds the labels of the boxes the writer ticked, in the form's order.</summary>
public record ContactMessage(string Name, string Email, string Message, DateTimeOffset SentAt, IReadOnlyList<string>? Interests = null);

/// <summary>Asks Cloudflare Turnstile whether the visitor passed the human check.</summary>
public interface ITurnstileVerifier
{
    Task<bool> VerifyAsync(string token, string? ip, CancellationToken ct);
}

/// <summary>Delivers a contact message to the site owner.</summary>
public interface IContactSender
{
    Task SendAsync(ContactMessage message, CancellationToken ct);
}

public static class ContactRules
{
    public const int MaxName = 100, MaxEmail = 200, MaxMessage = 2000;

    /// <summary>
    /// The "What are you looking for?" boxes on the contact form: the key the page sends, and the label the owner reads.
    /// Only these keys are accepted, so nothing the visitor types ends up in this part of the email.
    /// </summary>
    public static readonly IReadOnlyList<(string Key, string Label)> InterestChoices =
    [
        ("website", "A new website or a move off my current one"),
        ("ai", "AI or platform work (secure AI workspace, automation, integrations)"),
        ("app", "A custom app or upgrading existing .NET software"),
        ("security", "Security and compliance readiness (like SOC 2)"),
        ("unsure", "Not sure yet, let's talk"),
    ];

    /// <summary>Keeps the known choices, once each, in the form's order. Unknown keys are ignored. None ticked is fine.</summary>
    public static IReadOnlyList<string> Interests(IEnumerable<string?>? keys)
    {
        var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in (keys ?? []).Take(InterestChoices.Count * 2))
            if (k is not null) picked.Add(k.Trim());
        return InterestChoices.Where(c => picked.Contains(c.Key)).Select(c => c.Label).ToList();
    }

    private static readonly Regex Controls = new(@"[\p{Cc}\p{Cf}  ]+", RegexOptions.Compiled);

    /// <summary>One line, no control characters: safe to use in an email header or a log line.</summary>
    public static string OneLine(string? s) => Controls.Replace(s ?? "", " ").Trim();

    /// <summary>Keeps line breaks (this is body text) but drops other control characters.</summary>
    public static string Body(string? s)
    {
        var sb = new StringBuilder();
        foreach (var c in (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n'))
            if (c == '\n' || !(char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                sb.Append(c);
        return sb.ToString().Trim();
    }

    public static (Dictionary<string, string> Errors, ContactMessage? Message) Validate(ContactInput i)
    {
        var errors = new Dictionary<string, string>();

        var name = OneLine(i.Name);
        if (name.Length == 0) errors["name"] = "Please tell us your name.";
        else if (name.Length > MaxName) errors["name"] = $"Name must be {MaxName} characters or fewer.";

        var email = (i.Email ?? "").Trim();
        if (!IsPlainEmail(email)) errors["email"] = "Please enter a valid email address.";

        var message = Body(i.Message);
        if (message.Length == 0) errors["message"] = "Please write a message.";
        else if (message.Length > MaxMessage) errors["message"] = $"Message must be {MaxMessage} characters or fewer.";

        return errors.Count > 0
            ? (errors, null)
            : (errors, new ContactMessage(name, email, message, DateTimeOffset.UtcNow, Interests(i.Interests)));
    }

    /// <summary>A single plain address: no line breaks, spaces, display names or lists.</summary>
    private static bool IsPlainEmail(string e)
    {
        if (e.Length is 0 or > MaxEmail) return false;
        if (e.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is ',' or ';' or '<' or '>' or '"')) return false;
        return MailAddress.TryCreate(e, out var m) && m.Address == e && m.Host.Contains('.');
    }
}

public static class ContactEndpoints
{
    public static void AddContact(this IServiceCollection services)
    {
        services.AddHttpClient<ITurnstileVerifier, TurnstileVerifier>(c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<IContactSender, ContactSender>();
    }

    public static void MapContact(this WebApplication app)
    {
        // The page asks for the public site key; the secret key never leaves the server.
        app.MapGet("/api/contact/config", (IConfiguration config) =>
            Results.Ok(new { siteKey = config["Turnstile:SiteKey"] }));

        app.MapPost("/api/contact", async (
            ContactInput input,
            HttpContext http,
            IConfiguration config,
            ITurnstileVerifier turnstile,
            IContactSender sender,
            ILogger<ContactMessage> log) =>
        {
            // Fail closed: without the secret key nothing can be checked, so nothing is accepted.
            if (string.IsNullOrWhiteSpace(config["Turnstile:SecretKey"]))
                return Results.Json(new { error = "The contact form is not switched on yet." }, statusCode: StatusCodes.Status503ServiceUnavailable);

            // Hidden trap field: people never see it, bots fill it in. Pretend it worked so they move on.
            if (!string.IsNullOrWhiteSpace(input.Website))
            {
                log.LogInformation("Contact form: trap field filled, message dropped.");
                return Results.Ok(new { ok = true });
            }

            var (errors, message) = ContactRules.Validate(input);
            if (message is null)
                return Results.BadRequest(new { error = "Please check the form.", fields = errors });

            var token = (input.Token ?? "").Trim();
            if (token.Length is 0 or > 2048
                || !await turnstile.VerifyAsync(token, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted))
                return Results.BadRequest(new { error = "We could not confirm you are a person. Please try again." });

            try { await sender.SendAsync(message, http.RequestAborted); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Contact form: could not deliver a message.");
                return Results.Json(new { error = "Sorry, that did not go through. Please try again later." }, statusCode: StatusCodes.Status502BadGateway);
            }
            return Results.Ok(new { ok = true });
        })
        .DisableAntiforgery() // anonymous public API: no cookies, no login, nothing to forge
        .RequireRateLimiting("contact")
        .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));
    }
}

public class TurnstileVerifier(HttpClient http, IConfiguration config, ILogger<TurnstileVerifier> log) : ITurnstileVerifier
{
    private const string Url = "https://challenges.cloudflare.com/turnstile/v0/siteverify";

    public async Task<bool> VerifyAsync(string token, string? ip, CancellationToken ct)
    {
        try
        {
            var form = new Dictionary<string, string>
            {
                ["secret"] = config["Turnstile:SecretKey"] ?? "",
                ["response"] = token,
            };
            if (!string.IsNullOrEmpty(ip)) form["remoteip"] = ip;

            using var res = await http.PostAsync(Url, new FormUrlEncodedContent(form), ct);
            if (!res.IsSuccessStatusCode) return false;
            using var doc = await System.Text.Json.JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.TryGetProperty("success", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogWarning(ex, "Turnstile check could not be completed; treating it as failed.");
            return false; // fail closed
        }
    }
}

/// <summary>
/// Emails the message to the owner through Azure Communication Services when
/// Contact:Acs:Endpoint, Contact:From and Contact:To are set. The app signs in as itself, so there is no password.
/// </summary>
public class ContactSender(IConfiguration config, ILogger<ContactSender> log) : IContactSender
{
    public async Task SendAsync(ContactMessage m, CancellationToken ct)
    {
        // Names, addresses and messages stay out of the log; they go only to the owner's inbox.
        log.LogInformation("Contact message received ({Length} characters).", m.Message.Length);

        var endpoint = config["Contact:Acs:Endpoint"];
        var mail = Compose(m, config);
        if (string.IsNullOrWhiteSpace(endpoint) || mail is null) return;

        // Waits only until Azure has accepted the message, not until it lands in the inbox.
        var client = new EmailClient(new Uri(endpoint), new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned));
        await client.SendAsync(WaitUntil.Started, mail, ct);
    }

    public static EmailMessage? Compose(ContactMessage m, IConfiguration config)
    {
        var from = config["Contact:From"];
        var to = config["Contact:To"];
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) return null;

        var looking = m.Interests is { Count: > 0 } ? string.Join("; ", m.Interests) : "Nothing ticked";
        var content = new EmailContent($"11-ol contact: {m.Name}")
        {
            PlainText = $"From: {m.Name} <{m.Email}>\nSent: {m.SentAt:u}\nLooking for: {looking}\n\n{m.Message}",
        };
        var mail = new EmailMessage(from, to, content);
        mail.ReplyTo.Add(new EmailAddress(m.Email)); // already checked as a single plain address
        return mail;
    }
}
