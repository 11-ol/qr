using Azure.Monitor.OpenTelemetry.AspNetCore;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using SkiaSharp;

var builder = WebApplication.CreateBuilder(args);

// The Angular dev server proxies /api to this app, so CORS is only needed
// if the front end is hosted on a different origin.
// Read when the services are built (not at startup) so hosting settings and tests can override it.
builder.Services.AddCors();
builder.Services.AddContact();
builder.Services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>().Configure<IConfiguration>((o, config) =>
{
    var origins = config.GetSection("AllowedOrigins").Get<string[]>() ?? [];
    if (origins.Length > 0)
        o.AddDefaultPolicy(p => p.WithOrigins(origins).WithMethods("GET", "POST", "DELETE").WithHeaders("X-Manage-Token", "Content-Type")
            .WithExposedHeaders("X-Qr-Ecc", "X-Qr-Width"));
});

// Card storage: SQLite file for now (ConnectionStrings:Cards); the SQL Server provider replaces this for Azure SQL.
builder.Services.AddDbContext<CardsDb>((sp, o) =>
    o.UseSqlite(sp.GetRequiredService<IConfiguration>().GetConnectionString("Cards") ?? "Data Source=cards.db"));

// Per-address limits on the card endpoints (requests per hour, settings under RateLimits:*PerHour).
// Behind a proxy/Azure the real client address needs forwarded headers configured at hosting time.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (ctx, ct) =>
    {
        ctx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await ctx.HttpContext.Response.WriteAsJsonAsync(new { error = "Too many requests from this address. Please try again later." }, ct);
    };
    void Limit(string name, string setting, int fallback) =>
        o.AddPolicy(name, http =>
        {
            var permits = http.RequestServices.GetRequiredService<IConfiguration>().GetValue<int?>($"RateLimits:{setting}") ?? fallback;
            return RateLimitPartition.GetFixedWindowLimiter(
                $"{name}:{ClientAddress.Key(http.Connection.RemoteIpAddress)}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromHours(1), QueueLimit = 0 });
        });
    Limit("create", "CreatePerHour", 10);
    Limit("delete", "DeletePerHour", 20);
    Limit("report", "ReportPerHour", 10);
    Limit("contact", "ContactPerHour", 5);
    Limit("qr", "QrPerHour", 1000); // the page previews as you type, so this is generous
});

// Sends requests, errors and logs to Application Insights when Azure provides the address.
if (!string.IsNullOrEmpty(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
    builder.Services.AddOpenTelemetry().UseAzureMonitor();

var app = builder.Build();
app.UseSecurityHeaders();

// QR codes on printed cards must point at the real site, so refuse to start in production without it.
if (!app.Environment.IsDevelopment())
{
    var publicUrl = app.Configuration["PublicBaseUrl"];
    if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri) || uri.IsLoopback)
        throw new InvalidOperationException("Set PublicBaseUrl to the public address of the site (for example https://example.com) before running outside Development.");
}

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<CardsDb>().Database.EnsureCreated();

app.UseCors();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

// GET /api/qr?text=...&format=png|svg&size=10&width=512&dark=000000&light=ffffff&ecc=M&download=true
// A simple link-style request for codes without a logo.
app.MapGet("/api/qr", (
    string? text,
    string? format,
    int? size,
    int? width,
    string? dark,
    string? light,
    string? ecc,
    bool? download) =>
    QrService.Render(new QrRequest(text, format, size, width, dark, light, ecc, download, null, null, null)))
    .RequireRateLimiting("qr");

// POST /api/qr (multipart/form-data): the same fields plus a logo file.
// Fields: text, format, size, width, dark, light, ecc, download, logo, logoSize, logoBackground
app.MapPost("/api/qr", async (HttpRequest request) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Send the options as multipart/form-data." });

    IFormCollection form;
    try { form = await request.ReadFormAsync(); }
    catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException or IOException)
    {
        return Results.BadRequest(new { error = "That upload could not be read." });
    }

    string? Field(string name) => form.TryGetValue(name, out var v) ? v.ToString() : null;
    int? IntField(string name) => int.TryParse(Field(name), out var n) ? n : null;
    bool? BoolField(string name) => bool.TryParse(Field(name), out var b) ? b : null;

    // A value that is present but not a number is an error, not "use the default".
    foreach (var name in new[] { "size", "width", "logoSize" })
    {
        var raw = Field(name);
        if (!string.IsNullOrWhiteSpace(raw) && IntField(name) is null)
            return Results.BadRequest(new { error = $"'{name}' must be a whole number." });
    }

    var file = form.Files.GetFile("logo");
    if (file is { Length: > QrService.MaxLogoBytes })
        return Results.BadRequest(new { error = "The logo must be 1 MB or smaller." });

    byte[]? logo = null;
    if (file is { Length: > 0 })
    {
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        logo = ms.ToArray();
    }

    return QrService.Render(new QrRequest(
        Field("text"), Field("format"), IntField("size"), IntField("width"),
        Field("dark"), Field("light"), Field("ecc"), BoolField("download"),
        logo, IntField("logoSize"), BoolField("logoBackground")));
})
.DisableAntiforgery() // anonymous public API: no cookies, no login, nothing to forge
.RequireRateLimiting("qr")
.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2 * 1024 * 1024));

app.UseRateLimiter();
app.MapContact();
// eCards publish strangers' details under our address and there is no takedown screen yet,
// so a live site leaves them off unless Cards:Enabled says otherwise.
var ecards = app.Configuration.GetValue<bool?>("Cards:Enabled") ?? app.Environment.IsDevelopment();
if (ecards) app.MapCards();
app.MapGet("/api/features", () => Results.Ok(new { ecards }));

// The built web page is copied into wwwroot when the app is published. API addresses never fall back to it.
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapFallbackToFile("{*path:nonfile:regex(^(?!api(/|$)).*$)}", "index.html");

app.Run();

public record QrRequest(
    string? Text,
    string? Format,
    int? Size,
    int? Width,
    string? Dark,
    string? Light,
    string? Ecc,
    bool? Download,
    byte[]? Logo,
    int? LogoSize,
    bool? LogoBackground);

public static class QrService
{
    public const int MaxTextLength = 1500;
    public const int MaxLogoBytes = 1024 * 1024;
    public const int MinWidth = 64;
    public const int MaxWidth = 4096;
    public const int MinLogoPercent = 10;
    public const int MaxLogoPercent = 22;
    public const int DefaultLogoPercent = 18;
    private const int MaxLogoPixels = 16_000_000;
    private const int LogoEmbedMaxSide = 512;

    private enum LogoKind { Png, Jpeg, Svg }

    public static IResult Render(QrRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Text))
            return Bad("Query parameter 'text' is required.");
        if (r.Text.Length > MaxTextLength)
            return Bad($"'text' must be {MaxTextLength} characters or fewer.");

        var fmt = (r.Format ?? "png").ToLowerInvariant();
        if (fmt is not ("png" or "svg"))
            return Bad("'format' must be 'png' or 'svg'.");

        var requestedSize = r.Size ?? 10;
        if (requestedSize is < 2 or > 40)
            return Bad("'size' must be between 2 and 40.");

        if (r.Width is { } w && (w < MinWidth || w > MaxWidth))
            return Bad($"'width' must be between {MinWidth} and {MaxWidth} pixels.");

        var darkHex = NormalizeHex(r.Dark, "000000");
        var lightHex = NormalizeHex(r.Light, "FFFFFF");
        if (darkHex is null || lightHex is null)
            return Bad("'dark' and 'light' must be 6-digit hex colors, e.g. 1a2b3c.");

        var level = (r.Ecc ?? "M").ToUpperInvariant() switch
        {
            "L" => QRCodeGenerator.ECCLevel.L,
            "M" => QRCodeGenerator.ECCLevel.M,
            "Q" => QRCodeGenerator.ECCLevel.Q,
            "H" => QRCodeGenerator.ECCLevel.H,
            _ => (QRCodeGenerator.ECCLevel?)null
        };
        if (level is null)
            return Bad("'ecc' must be one of L, M, Q, H.");

        // Logo checks.
        var hasLogo = r.Logo is { Length: > 0 };
        var logoPercent = r.LogoSize ?? DefaultLogoPercent;
        if (hasLogo && (logoPercent < MinLogoPercent || logoPercent > MaxLogoPercent))
            return Bad($"'logoSize' must be between {MinLogoPercent} and {MaxLogoPercent} percent.");

        LogoKind kind = default;
        if (hasLogo)
        {
            if (r.Logo!.Length > MaxLogoBytes)
                return Bad("The logo must be 1 MB or smaller.");
            var detected = DetectLogo(r.Logo);
            if (detected is null)
                return Bad("The logo must be a PNG, JPG or SVG image.");
            kind = detected.Value;
            if (kind == LogoKind.Svg && fmt == "png")
                return Bad("SVG logos can only be used with SVG output. Upload a PNG or JPG logo for PNG output, or switch the format to SVG.");
        }

        // A logo hides part of the code, so make sure there is enough error correction left.
        if (hasLogo)
        {
            var minimum = logoPercent > 15 ? QRCodeGenerator.ECCLevel.H : QRCodeGenerator.ECCLevel.Q;
            if (level.Value < minimum) level = minimum;
        }

        QRCodeData data;
        try
        {
            using var generator = new QRCodeGenerator();
            data = generator.CreateQrCode(r.Text, level.Value);
        }
        catch (Exception ex) when (ex is QRCoder.Exceptions.DataTooLongException)
        {
            return Bad("That text is too long to fit in a QR code at this error-correction level.");
        }

        // The matrix includes the 4-square quiet zone on each side, so the final
        // width is simply pixels-per-square times the matrix size.
        var modules = data.ModuleMatrix.Count;
        var pixelsPerModule = r.Width is { } target
            ? Math.Max(1, (int)Math.Round(target / (double)modules))
            : requestedSize;
        var actualWidth = pixelsPerModule * modules;

        var fileName = r.Download == true ? $"qr-code.{fmt}" : null;
        var headers = new Dictionary<string, string>
        {
            ["X-Qr-Ecc"] = level.Value.ToString(),
            ["X-Qr-Width"] = actualWidth.ToString()
        };

        byte[] body;
        string contentType;

        if (fmt == "svg")
        {
            SvgQRCode.SvgLogo? svgLogo = null;
            if (hasLogo)
            {
                if (kind == LogoKind.Svg)
                {
                    var svgText = ReadSafeSvg(r.Logo!);
                    if (svgText is null)
                        return Bad("That SVG logo could not be read. Use a plain SVG without a DOCTYPE or external references.");
                    svgLogo = new SvgQRCode.SvgLogo(svgText, logoPercent, r.LogoBackground ?? true, iconEmbedded: false);
                }
                else
                {
                    var png = NormalizeRasterLogo(r.Logo!);
                    if (png is null)
                        return Bad("That logo image could not be read.");
                    svgLogo = new SvgQRCode.SvgLogo(png, logoPercent, r.LogoBackground ?? true);
                }
            }

            var svg = new SvgQRCode(data).GetGraphic(
                pixelsPerModule, $"#{darkHex}", $"#{lightHex}", drawQuietZones: true,
                SvgQRCode.SizingMode.WidthHeightAttribute, svgLogo);
            body = Encoding.UTF8.GetBytes(svg);
            contentType = "image/svg+xml";
        }
        else
        {
            var png = new PngByteQRCode(data).GetGraphic(
                pixelsPerModule, ToRgba(darkHex), ToRgba(lightHex), drawQuietZones: true);
            if (hasLogo)
            {
                var withLogo = CompositeLogo(png, r.Logo!, logoPercent, r.LogoBackground ?? true,
                    modules, pixelsPerModule, lightHex);
                if (withLogo is null)
                    return Bad("That logo image could not be read.");
                png = withLogo;
            }
            body = png;
            contentType = "image/png";
        }

        return new FileWithHeadersResult(body, contentType, fileName, headers);
    }

    private static IResult Bad(string message) => Results.BadRequest(new { error = message });

    private static LogoKind? DetectLogo(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return LogoKind.Png;
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return LogoKind.Jpeg;
        // SVG is text: look for an <svg tag near the start (after an optional BOM, XML prolog or comments).
        var head = Encoding.UTF8.GetString(b, 0, Math.Min(b.Length, 2048));
        return head.Contains("<svg", StringComparison.OrdinalIgnoreCase) ? LogoKind.Svg : null;
    }

    /// <summary>
    /// Returns the SVG text only if it is well-formed XML with a root element named svg and no DTD
    /// (no entity tricks) and no external references.
    /// </summary>
    private static string? ReadSafeSvg(byte[] bytes)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxLogoBytes
            };
            using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
            var doc = new XmlDocument { XmlResolver = null };
            doc.Load(reader);
            if (doc.DocumentElement?.LocalName != "svg") return null;
            var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿');
            // Embedded as an <image> data URI the file cannot run script or load anything, but
            // refuse external references anyway so the result stays self-contained.
            if (Regex.IsMatch(text, @"(href|src)\s*=\s*[""']\s*(https?:|//|file:)", RegexOptions.IgnoreCase))
                return null;
            return text;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes a PNG or JPG logo, caps its size and re-encodes it as PNG. This also strips
    /// any extra data hidden in the file.
    /// </summary>
    private static byte[]? NormalizeRasterLogo(byte[] bytes)
    {
        using var bitmap = DecodeLimited(bytes);
        if (bitmap is null) return null;

        var scale = Math.Min(1.0, LogoEmbedMaxSide / (double)Math.Max(bitmap.Width, bitmap.Height));
        SKBitmap target = bitmap;
        SKBitmap? resized = null;
        if (scale < 1.0)
        {
            var info = new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)));
            resized = bitmap.Resize(info, SKFilterQuality.High);
            if (resized is null) return null;
            target = resized;
        }

        try
        {
            using var image = SKImage.FromBitmap(target);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data?.ToArray();
        }
        finally { resized?.Dispose(); }
    }

    internal static SKBitmap? DecodeLimited(byte[] bytes)
    {
        try
        {
            using var codec = SKCodec.Create(new SKMemoryStream(bytes));
            if (codec is null) return null;
            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaxLogoPixels) return null;
            return SKBitmap.Decode(codec, new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static byte[]? CompositeLogo(byte[] qrPng, byte[] logoBytes, int percent, bool background,
        int modules, int pixelsPerModule, string lightHex)
    {
        using var logo = DecodeLimited(logoBytes);
        if (logo is null) return null;
        using var qr = SKBitmap.Decode(qrPng);
        if (qr is null) return null;

        // The logo is sized against the code itself, without the quiet zone.
        var codeWidth = (modules - 8) * pixelsPerModule;
        var boxSide = Math.Max(pixelsPerModule * 3, (int)Math.Round(codeWidth * percent / 100.0));
        var fit = Math.Min(boxSide / (double)logo.Width, boxSide / (double)logo.Height);
        var drawW = Math.Max(1, (int)Math.Round(logo.Width * fit));
        var drawH = Math.Max(1, (int)Math.Round(logo.Height * fit));
        var cx = qr.Width / 2f;
        var cy = qr.Height / 2f;

        using var surface = SKSurface.Create(new SKImageInfo(qr.Width, qr.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.DrawBitmap(qr, 0, 0);

        if (background)
        {
            var pad = pixelsPerModule; // one square of breathing room
            var rect = new SKRect(cx - drawW / 2f - pad, cy - drawH / 2f - pad, cx + drawW / 2f + pad, cy + drawH / 2f + pad);
            using var fill = new SKPaint { Color = SKColor.Parse(lightHex), IsAntialias = false, Style = SKPaintStyle.Fill };
            canvas.DrawRect(rect, fill);
        }

        var dest = new SKRect(cx - drawW / 2f, cy - drawH / 2f, cx + drawW / 2f, cy + drawH / 2f);
        using var logoImage = SKImage.FromBitmap(logo);
        using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
        canvas.DrawImage(logoImage, dest, paint);

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        return encoded?.ToArray();
    }

    private static string? NormalizeHex(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var v = value.TrimStart('#');
        return Regex.IsMatch(v, "^[0-9a-fA-F]{6}$") ? v.ToUpperInvariant() : null;
    }

    private static byte[] ToRgba(string hex) =>
        [Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16), 255];
}

/// <summary>A file response that also carries the effective settings in headers.</summary>
public sealed class FileWithHeadersResult(byte[] body, string contentType, string? fileName, IDictionary<string, string> headers) : IResult
{
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var response = httpContext.Response;
        response.ContentType = contentType;
        response.ContentLength = body.Length;
        foreach (var (k, v) in headers) response.Headers[k] = v;
        if (fileName is not null)
            response.Headers.ContentDisposition = $"attachment; filename={fileName}";
        await response.Body.WriteAsync(body);
    }
}

public partial class Program { }
