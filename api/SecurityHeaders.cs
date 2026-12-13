using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>Headers that tell browsers to refuse foreign scripts, framing and type guessing.</summary>
public static partial class SecurityHeaders
{
    [GeneratedRegex("<script>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex InlineScript();

    /// <summary>The page's own inline scripts are allowed by their fingerprint; any other inline script is refused.</summary>
    public static string Policy(string indexHtml)
    {
        var hashes = InlineScript().Matches(indexHtml.Replace("\r\n", "\n"))
            .Select(m => $" 'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(m.Groups[1].Value)))}'");
        return $"default-src 'self'; script-src 'self'{string.Concat(hashes)}; style-src 'self' 'unsafe-inline'; " +
            "img-src 'self' data: blob:; font-src 'self' data:; object-src 'none'; frame-ancestors 'none'; base-uri 'self'";
    }

    public static void UseSecurityHeaders(this WebApplication app)
    {
        var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
        var html = "";
        if (index.Exists)
        {
            using var reader = new StreamReader(index.CreateReadStream());
            html = reader.ReadToEnd();
        }
        var policy = Policy(html);

        app.Use((context, next) =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = policy;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "same-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            if (context.Request.IsHttps) headers.StrictTransportSecurity = "max-age=31536000";
            return next(context);
        });
    }
}
