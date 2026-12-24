using Cubby.Data;
using Cubby.Shop;

namespace Cubby.Security;

/// <summary>One line of the security log, as staff see it on the Security page.</summary>
public sealed record SecurityEvent(string At, string Kind, string? Email, string? Ip, string? Detail);

/// <summary>The Security page: whether the staff member has two-step sign-in on, which robot check runs, and the log.</summary>
public sealed record SecurityInfo(bool TwoStep, string Captcha, SecurityEvent[] Events);

/// <summary>
/// Staff sign-ins, staff changes and addresses shut out for flooding, kept in the database for the Security page.
/// Never write a password, code, session token or provider key here.
/// </summary>
public sealed class SecurityLog(Database db, TimeProvider clock, ILogger<SecurityLog> log)
{
    /// <summary>The log keeps this many lines; older ones are removed by the upkeep.</summary>
    public const int Keep = 10_000;

    public void Add(string kind, string? email, string? ip, string? detail = null)
    {
        var at = Rules.Iso(clock.GetUtcNow());
        db.Run($"INSERT INTO security_events (at, kind, email, ip, detail) VALUES ({at}, {kind}, {email}, {ip}, {detail})");
        log.LogInformation("Security log: {Kind} {Detail}", kind, detail);
    }

    /// <summary>Newest first.</summary>
    public SecurityEvent[] Latest(int count = 100) =>
    [
        .. db.All($"SELECT at, kind, email, ip, detail FROM security_events ORDER BY id DESC LIMIT {count}")
            .Select(row => new SecurityEvent(row.Text("at"), row.Text("kind"), row.TextOrNull("email"), row.TextOrNull("ip"), row.TextOrNull("detail"))),
    ];

    public void Sweep() => db.Run($"DELETE FROM security_events WHERE id <= (SELECT MAX(id) FROM security_events) - {Keep}");
}
