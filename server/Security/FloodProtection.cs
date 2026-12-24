using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Cubby.Data;
using Cubby.Shop;

namespace Cubby.Security;

/// <summary>The named limits a route can count against, besides the limits for every request and every change.</summary>
public enum RouteLimit { Orders, Payments, SignIns, Accounts, Captchas, Uploads }

/// <summary>Route metadata: the named limit the route counts against.</summary>
public sealed record LimitedBy(RouteLimit Kind);

/// <summary>
/// How many requests one address may make. Many phones in Bangladesh share one address, so these are not tight.
/// Every route that costs money, stock or processor time counts against one of the named limits as well.
/// </summary>
public sealed record Limits
{
    /// <summary>Requests to /api in a minute.</summary>
    public int Requests { get; init; } = 600;

    /// <summary>Requests that change something, in a minute.</summary>
    public int Changes { get; init; } = 120;

    /// <summary>Orders placed in ten minutes.</summary>
    public int Orders { get; init; } = 30;

    /// <summary>Payments started or checked, in a minute.</summary>
    public int Payments { get; init; } = 60;

    /// <summary>Sign-ins and other password checks, in a minute.</summary>
    public int SignIns { get; init; } = 30;

    /// <summary>New accounts in an hour.</summary>
    public int Accounts { get; init; } = 20;

    /// <summary>Robot checks asked for, in a minute.</summary>
    public int Captchas { get; init; } = 60;

    /// <summary>Files uploaded by staff, in a minute.</summary>
    public int Uploads { get; init; } = 60;

    /// <summary>An address refused this many times in a minute is shut out.</summary>
    public int RefusalsToShutOut { get; init; } = 300;

    public TimeSpan ShutOutFor { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Counts requests by address and refuses those over a limit. It is kept in memory, so run one server process.
/// It slows down one busy address. It does not stop a large DDoS attack, which needs a service in front of the shop.
/// </summary>
public sealed class FloodProtection(SecurityLog log, TimeProvider clock)
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private Limits limits = new();
    private readonly ConcurrentDictionary<(string Bucket, string Key), Window> windows = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> shutOut = new();

    public Limits Limits => limits;

    public void Configure(Limits next) => limits = next;

    /// <summary>
    /// The shopper's address. X-Forwarded-For is read only when the connection comes from a trusted proxy, and only
    /// as far back as trusted proxies wrote it: anyone can send that header, so the hops before them are not believed.
    /// </summary>
    public static IPAddress ClientOf(HttpContext context, IReadOnlyList<IPNetwork> trusted)
    {
        var address = Plain(context.Connection.RemoteIpAddress ?? IPAddress.Loopback);
        if (!IsTrusted(address, trusted)) return address;
        var hops = context.Request.Headers["X-Forwarded-For"]
            .SelectMany(value => (value ?? "").Split(','))
            .Select(hop => hop.Trim())
            .Where(hop => hop.Length > 0)
            .ToArray();
        for (var i = hops.Length - 1; i >= 0; i--)
        {
            if (!TryRead(hops[i], out var hop)) return address;
            address = hop;
            if (!IsTrusted(hop, trusted)) return hop;
        }
        return address;
    }

    /// <summary>The key an address is counted by. An IPv6 address counts by its /64, which one customer usually holds whole.</summary>
    public static string KeyOf(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetworkV6) return ip;
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    /// <summary>Until when an address is shut out, or null.</summary>
    public DateTimeOffset? ShutOutUntil(string ip) =>
        shutOut.TryGetValue(KeyOf(ip), out var until) && until > clock.GetUtcNow() ? until : null;

    /// <summary>Counts an /api request against the limits it falls under, and throws a 429 when one is over.</summary>
    public void Block(HttpContext context, string ip)
    {
        var request = context.Request;
        if (!request.Path.StartsWithSegments("/api")) return;
        var key = KeyOf(ip);
        var wait = Count("requests", key, limits.Requests, Minute);
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            wait = Longer(wait, Count("changes", key, limits.Changes, Minute));
        if (context.GetEndpoint()?.Metadata.GetMetadata<LimitedBy>() is { } named)
        {
            var (max, period) = named.Kind switch
            {
                RouteLimit.Orders => (limits.Orders, TimeSpan.FromMinutes(10)),
                RouteLimit.Payments => (limits.Payments, Minute),
                RouteLimit.SignIns => (limits.SignIns, Minute),
                RouteLimit.Accounts => (limits.Accounts, TimeSpan.FromHours(1)),
                RouteLimit.Captchas => (limits.Captchas, Minute),
                _ => (limits.Uploads, Minute),
            };
            wait = Longer(wait, Count(Json.EnumName(named.Kind), key, max, period));
        }
        if (wait is not { } refused) return;

        if (Count("refusals", key, limits.RefusalsToShutOut - 1, Minute) is not null && ShutOutUntil(ip) is null)
        {
            shutOut[key] = clock.GetUtcNow() + limits.ShutOutFor;
            log.Add("address shut out", null, ip, $"Refused {limits.RefusalsToShutOut} requests in a minute, so shut out for {limits.ShutOutFor.TotalMinutes:0} minutes.");
        }
        throw new ShopException(429, $"Too many requests from your network. Please wait {Spoken(refused)} and try again.") { RetryAfter = refused };
    }

    /// <summary>Forgets windows that have ended and shut-outs that are over.</summary>
    public void Sweep()
    {
        var now = clock.GetUtcNow();
        foreach (var (key, window) in windows)
            if (window.Ends <= now) windows.TryRemove(key, out _);
        foreach (var (key, until) in shutOut)
            if (until <= now) shutOut.TryRemove(key, out _);
    }

    /// <summary>Adds one to a count, and says how long to wait when it is over the most allowed.</summary>
    private TimeSpan? Count(string bucket, string key, int max, TimeSpan period)
    {
        var now = clock.GetUtcNow();
        var window = windows.GetOrAdd((bucket, key), _ => new Window(now, period));
        lock (window)
        {
            if (window.Ends <= now) window.Restart(now, period);
            window.Count++;
            return window.Count > max ? window.Ends - now : null;
        }
    }

    private static TimeSpan? Longer(TimeSpan? a, TimeSpan? b) => a is null ? b : b is null ? a : a > b ? a : b;

    private static string Spoken(TimeSpan wait) => wait <= Minute ? "a minute" : $"{Math.Ceiling(wait.TotalMinutes):0} minutes";

    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool IsTrusted(IPAddress address, IReadOnlyList<IPNetwork> trusted) => trusted.Any(network => network.Contains(address));

    private static bool TryRead(string text, out IPAddress address)
    {
        if (IPAddress.TryParse(text, out var parsed) || IPEndPoint.TryParse(text, out var endPoint) && (parsed = endPoint.Address) is not null)
        {
            address = Plain(parsed);
            return true;
        }
        address = IPAddress.None;
        return false;
    }

    private sealed class Window(DateTimeOffset start, TimeSpan period)
    {
        public DateTimeOffset Ends { get; private set; } = start + period;
        public int Count { get; set; }

        public void Restart(DateTimeOffset now, TimeSpan length)
        {
            Ends = now + length;
            Count = 0;
        }
    }
}
