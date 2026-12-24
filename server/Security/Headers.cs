using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Cubby.Security;

/// <summary>
/// The security headers on every answer, with the content policy. The policy allows no inline script or style except
/// the two in client/index.html, allowed by their fingerprints, which are read when the server starts: restart it
/// after a build that changes them. A new outside service needs a line here.
/// </summary>
public static partial class Headers
{
    /// <summary>Cloudflare Turnstile, allowed only when its keys are set.</summary>
    public const string Turnstile = "https://challenges.cloudflare.com";

    public static string ContentPolicy(Settings settings, string? clientFolder)
    {
        var page = clientFolder is null ? "" : File.ReadAllText(Path.Combine(clientFolder, "index.html"));
        var turnstile = settings.TurnstileSiteKey is not null && settings.TurnstileSecretKey is not null;
        string[] scripts = ["'self'", .. Fingerprints(InlineScripts(), page), .. turnstile ? new[] { Turnstile } : []];
        string[] styles = ["'self'", .. Fingerprints(InlineStyles(), page)];
        return string.Join("; ",
            "default-src 'self'",
            $"script-src {string.Join(' ', scripts)}",
            $"style-src {string.Join(' ', styles)}",
            // Models bring their textures as blobs; the QR code for two-step sign-in is a data address.
            "img-src 'self' data: blob:",
            "font-src 'self' data:",
            "connect-src 'self'",
            $"frame-src {(turnstile ? Turnstile : "'none'")}",
            "worker-src 'none'",
            "object-src 'none'",
            "base-uri 'none'",
            "form-action 'self'",
            "frame-ancestors 'none'");
    }

    public static void Add(HttpResponse response, string policy, bool https)
    {
        var headers = response.Headers;
        headers.ContentSecurityPolicy = policy;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        if (https) headers.StrictTransportSecurity = "max-age=31536000";
    }

    /// <summary>'sha256-…' for the text inside each inline tag, as the browser works it out.</summary>
    private static IEnumerable<string> Fingerprints(Regex tags, string page) =>
        tags.Matches(page)
            .Select(match => $"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(match.Groups[1].Value)))}'")
            .Distinct();

    /// <summary>Script tags without src.</summary>
    [GeneratedRegex(@"<script\b(?![^>]*\bsrc\s*=)[^>]*>(.*?)</script\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex InlineScripts();

    [GeneratedRegex(@"<style\b[^>]*>(.*?)</style\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex InlineStyles();
}
