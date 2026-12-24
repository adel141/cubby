using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Cubby;

/// <summary>
/// What the server reads from .env, in the folder it is started from, and from the environment, which wins.
/// .env.example names every setting. None of these is ever sent to a page or written to a log.
/// </summary>
public sealed record Settings
{
    public int Port { get; init; } = 4000;
    public string Host { get; init; } = "localhost";

    /// <summary>The address shoppers use, such as https://your-shop.example. Null while trying the shop on a computer.</summary>
    public string? PublicUrl { get; init; }

    public string AdminEmail { get; init; } = "admin@cubby.example";
    public string? AdminPassword { get; init; }
    public string DataDir { get; init; } = "data";

    /// <summary>ASPNETCORE_ENVIRONMENT=Development, as npm run dev sets it. Only then is the pretend provider offered.</summary>
    public bool Development { get; init; }

    public string? BkashAppKey { get; init; }
    public string? BkashAppSecret { get; init; }
    public string? BkashUsername { get; init; }
    public string? BkashPassword { get; init; }
    public string? NagadMerchantId { get; init; }
    public string? NagadPublicKey { get; init; }
    public string? NagadPrivateKey { get; init; }

    /// <summary>False talks to the bKash and Nagad sandboxes. True takes real money.</summary>
    public bool PaymentsLive { get; init; }

    /// <summary>Where bKash and Nagad answer, in place of their sandbox or live addresses. Never read from .env: only tests set these, to reach stand-ins.</summary>
    public string? BkashUrl { get; init; }

    public string? NagadUrl { get; init; }

    public string? TurnstileSiteKey { get; init; }
    public string? TurnstileSecretKey { get; init; }

    /// <summary>Only these proxies may tell the shop who a shopper is.</summary>
    public IReadOnlyList<IPNetwork> TrustedProxies { get; init; } = [];

    /// <summary>How slow each password hash is. Tests lower it.</summary>
    public int PasswordIterations { get; init; } = 600_000;

    public string DatabasePath => Path.Combine(DataDir, "shop.db");

    public string UploadsDir => Path.Combine(DataDir, "uploads");

    public static Settings Load(string folder, IDictionary? environment = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var file = Path.Combine(folder, ".env");
        if (File.Exists(file))
            foreach (var (key, value) in ReadDotEnv(File.ReadAllLines(file))) values[key] = value;
        foreach (DictionaryEntry entry in environment ?? Environment.GetEnvironmentVariables())
            values[(string)entry.Key] = entry.Value as string ?? "";

        string? Get(string key) => values.TryGetValue(key, out var value) && value.Trim().Length > 0 ? value.Trim() : null;

        var port = Get("PORT") is { } portText
            ? int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and < 65536
                ? number
                : throw new InvalidOperationException($"PORT in .env must be a number between 1 and 65535, not {portText}.")
            : 4000;

        return new Settings
        {
            Port = port,
            Host = Get("HOST") ?? "localhost",
            PublicUrl = Get("PUBLIC_URL")?.TrimEnd('/'),
            AdminEmail = Get("ADMIN_EMAIL")?.ToLowerInvariant() ?? "admin@cubby.example",
            AdminPassword = Get("ADMIN_PASSWORD"),
            DataDir = Path.GetFullPath(Get("DATA_DIR") ?? "data", folder),
            Development = string.Equals(Get("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase),
            BkashAppKey = Get("BKASH_APP_KEY"),
            BkashAppSecret = Get("BKASH_APP_SECRET"),
            BkashUsername = Get("BKASH_USERNAME"),
            BkashPassword = Get("BKASH_PASSWORD"),
            NagadMerchantId = Get("NAGAD_MERCHANT_ID"),
            NagadPublicKey = Get("NAGAD_PUBLIC_KEY"),
            NagadPrivateKey = Get("NAGAD_PRIVATE_KEY"),
            PaymentsLive = string.Equals(Get("PAYMENTS_LIVE"), "true", StringComparison.OrdinalIgnoreCase),
            TurnstileSiteKey = Get("TURNSTILE_SITE_KEY"),
            TurnstileSecretKey = Get("TURNSTILE_SECRET_KEY"),
            TrustedProxies = ParseProxies(Get("TRUSTED_PROXIES")),
        };
    }

    /// <summary>KEY=value lines. Blank lines and lines starting with # are skipped; quotes around a value are dropped.</summary>
    public static IEnumerable<(string Key, string Value)> ReadDotEnv(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].TrimStart();
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0]) value = value[1..^1];
            yield return (key, value);
        }
    }

    private static IReadOnlyList<IPNetwork> ParseProxies(string? text) =>
    [
        .. (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(entry =>
        {
            if (entry.Contains('/')) return IPNetwork.Parse(entry);
            var address = IPAddress.Parse(entry);
            return new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : 32);
        }),
    ];
}
