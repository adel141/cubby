using System.Collections.Concurrent;
using Cubby.Shop;

namespace Cubby.Security;

/// <summary>
/// Counts wrong passwords and codes. After 3 for an address or an email, signing in needs the robot check. After 8
/// from one address in 15 minutes, that address must wait. An email is never stopped this way, or anyone could lock
/// someone out by typing their email. Kept in memory, so run one server process.
/// </summary>
public sealed class LoginGuard(SecurityLog log, TimeProvider clock)
{
    public const int CaptchaAfter = 3;
    public const int StopAfter = 8;
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<string, Tally> byAddress = new();
    private readonly ConcurrentDictionary<string, Tally> byEmail = new(StringComparer.Ordinal);

    /// <summary>Throws a 429 when the address has had too many wrong tries lately.</summary>
    public void Check(string ip, string email)
    {
        if (Count(byAddress, FloodProtection.KeyOf(ip)) is (var wrong, var ends) && wrong >= StopAfter)
            throw new ShopException(429, "Too many wrong passwords from your network. Please wait 15 minutes and try again.")
            {
                RetryAfter = ends - clock.GetUtcNow(),
            };
    }

    public bool NeedsCaptcha(string ip, string email) =>
        Count(byAddress, FloodProtection.KeyOf(ip))?.Wrong >= CaptchaAfter || Count(byEmail, email)?.Wrong >= CaptchaAfter;

    public void Fail(string ip, string email)
    {
        var wrong = Add(byAddress, FloodProtection.KeyOf(ip));
        Add(byEmail, email);
        if (wrong == StopAfter) log.Add("sign-ins stopped", null, ip, $"{StopAfter} wrong passwords or codes in 15 minutes.");
    }

    /// <summary>A right password clears the email's count. The address keeps its count, so a known account cannot reset it.</summary>
    public void Succeed(string email) => byEmail.TryRemove(email, out _);

    public void Sweep()
    {
        var now = clock.GetUtcNow();
        foreach (var counts in new[] { byAddress, byEmail })
            foreach (var (key, tally) in counts)
                if (tally.Ends <= now) counts.TryRemove(key, out _);
    }

    private (int Wrong, DateTimeOffset Ends)? Count(ConcurrentDictionary<string, Tally> counts, string key)
    {
        if (!counts.TryGetValue(key, out var tally)) return null;
        lock (tally) return tally.Ends > clock.GetUtcNow() ? (tally.Wrong, tally.Ends) : null;
    }

    private int Add(ConcurrentDictionary<string, Tally> counts, string key)
    {
        var now = clock.GetUtcNow();
        var tally = counts.GetOrAdd(key, _ => new Tally { Ends = now + Period });
        lock (tally)
        {
            if (tally.Ends <= now)
            {
                tally.Ends = now + Period;
                tally.Wrong = 0;
            }
            return ++tally.Wrong;
        }
    }

    private sealed class Tally
    {
        public DateTimeOffset Ends { get; set; }
        public int Wrong { get; set; }
    }
}
