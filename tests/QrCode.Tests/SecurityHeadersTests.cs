using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

public class SecurityHeadersTests
{
    [Fact]
    public void The_policy_allows_only_the_pages_own_inline_scripts()
    {
        var policy = SecurityHeaders.Policy("<html><script>alert(1)</script><script src=\"main.js\"></script></html>");
        // SHA-256 of "alert(1)"
        Assert.Contains("script-src 'self' 'sha256-bhHHL3z2vDgxUt0W3dWQOrprscmda2Y5pLsLg4GF+pI='", policy);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
    }

    [Fact]
    public async Task Every_answer_carries_the_protective_headers()
    {
        using var factory = new WebApplicationFactory<Program>();
        var response = await factory.CreateClient().GetAsync("/api/health");
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
    }
}
