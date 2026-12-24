using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Cubby.Data;
using Cubby.Security;
using Cubby.Shop;
using Microsoft.Data.Sqlite;

namespace Cubby.Accounts;

/// <summary>A staff account, as the Staff page lists it.</summary>
public sealed record StaffMember(long Id, string Email, string Name, bool TwoStep);

/// <summary>What the page shows to set up two-step sign-in: the key, and the same key as a QR code picture.</summary>
public sealed record TwoStepOffer(string Secret, string Picture);

/// <summary>A new session. The token goes only into the HttpOnly cookie; the database keeps its SHA-256.</summary>
public sealed record SignedIn(User User, string Token, DateTimeOffset Expires);

/// <summary>
/// Accounts, sign-in, sessions, staff and two-step sign-in. Password hashes and session tokens never leave the server,
/// and no password, code or token is written to a log.
/// </summary>
public sealed class AccountService(Database db, Store store, Passwords passwords, LoginGuard guard, SecurityLog log, TimeProvider clock)
{
    public static readonly TimeSpan CustomerSession = TimeSpan.FromDays(30);
    public static readonly TimeSpan StaffSession = TimeSpan.FromHours(12);
    private static readonly TimeSpan OfferLasts = TimeSpan.FromMinutes(10);

    private const string WrongPassword = "That email and password do not match.";
    private const string CodeFailed = "That code did not work. Use the newest code in the app, and check that your phone's clock is right.";
    private const string EmailTaken = "There is already an account with that email. Sign in instead.";
    private const string StaffEmailTaken = "That email already has an account. Staff need a new account of their own, so use another email.";

    private readonly ConcurrentDictionary<long, (string Secret, DateTimeOffset Until)> offers = new();

    private DateTimeOffset Now => clock.GetUtcNow();

    public async Task<User> CreateUser(string name, string email, string password, Role role)
    {
        RequireNewEmail(email, EmailTaken);
        return Insert(name, email, await passwords.Hash(password), role, EmailTaken);
    }

    /// <summary>A new customer account, signed in at once.</summary>
    public async Task<SignedIn> Register(RegisterInput input)
    {
        if (Passwords.TooEasy(input.Password, input.Email) is { } easy) throw new ShopException(400, easy);
        var user = await CreateUser(input.Name, input.Email, input.Password, Role.Customer);
        return StartSession(user);
    }

    /// <summary>
    /// Checks the password slowly, and the code from the phone when two-step sign-in is on. Without an account, a
    /// made-up hash is checked instead, so a failure looks and takes the same whether the account exists or not.
    /// </summary>
    public async Task<SignedIn> SignIn(SignInInput input, string ip)
    {
        guard.Check(ip, input.Email);
        var row = db.One($"SELECT id, email, name, role, password_hash, two_step_secret, two_step_used FROM users WHERE email = {input.Email}");
        var matches = await passwords.Matches(input.Password, row?.Text("password_hash") ?? passwords.Dummy);
        if (row is null || !matches)
        {
            guard.Fail(ip, input.Email);
            throw new ShopException(401, WrongPassword, guard.NeedsCaptcha(ip, input.Email) ? "captcha" : null);
        }

        var user = ReadUser(row);
        if (row.TextOrNull("two_step_secret") is { } secret)
        {
            if (input.Code is null) throw new ShopException(401, "Enter the 6-digit code from your authenticator app.", "code");
            if (!UseCode(user.Id, secret, input.Code, row.Long("two_step_used")))
            {
                guard.Fail(ip, input.Email);
                throw new ShopException(401, CodeFailed, "code");
            }
        }

        guard.Succeed(input.Email);
        if (user.Role == Role.Admin) log.Add("admin signed in", user.Email, ip);
        return StartSession(user);
    }

    /// <summary>The account a session cookie belongs to, or null when it is unknown or has run out.</summary>
    public User? UserForSession(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        var row = db.One($"""
            SELECT users.id, users.email, users.name, users.role FROM sessions JOIN users ON users.id = sessions.user_id
            WHERE sessions.token_hash = {HashToken(token)} AND sessions.expires_at > {Now.ToUnixTimeSeconds()}
            """);
        return row is null ? null : ReadUser(row);
    }

    public void SignOut(string? token)
    {
        if (!string.IsNullOrEmpty(token)) db.Run($"DELETE FROM sessions WHERE token_hash = {HashToken(token)}");
    }

    /// <summary>A new password signs the account out everywhere except here.</summary>
    public async Task ChangePassword(User? user, string current, string next, string? keepToken, string ip)
    {
        if (user is null) throw new ShopException(401, "Sign in first.");
        guard.Check(ip, user.Email);
        if (!await passwords.Matches(current, StoredHash(user.Id)))
        {
            guard.Fail(ip, user.Email);
            throw new ShopException(400, "Your current password is not right.");
        }
        if (Passwords.TooEasy(next, user.Email) is { } easy) throw new ShopException(400, easy);
        var hash = await passwords.Hash(next);
        var keep = keepToken is null ? "" : HashToken(keepToken);
        db.Transaction(() =>
        {
            db.Run($"UPDATE users SET password_hash = {hash} WHERE id = {user.Id}");
            db.Run($"DELETE FROM sessions WHERE user_id = {user.Id} AND token_hash <> {keep}");
        });
        if (user.Role == Role.Admin) log.Add("password changed", user.Email, ip);
    }

    public StaffMember[] Staff(User? by)
    {
        ShopService.RequireAdmin(by);
        return [.. db.All($"SELECT id, email, name, two_step_secret FROM users WHERE role = {Role.Admin} ORDER BY id").Select(ReadStaff)];
    }

    /// <summary>
    /// Always a new account, and only with the password of whoever adds it. A customer is never made staff: anyone
    /// can register with an email that is not theirs.
    /// </summary>
    public async Task<StaffMember> AddStaff(User? by, NewStaffInput input, string ip)
    {
        ShopService.RequireAdmin(by);
        guard.Check(ip, by!.Email);
        if (!await passwords.Matches(input.Current, StoredHash(by.Id)))
        {
            guard.Fail(ip, by.Email);
            throw new ShopException(400, "Your own password is not right.");
        }
        if (Passwords.TooEasy(input.Password, input.Email) is { } easy) throw new ShopException(400, easy);
        RequireNewEmail(input.Email, StaffEmailTaken);
        var user = Insert(input.Name, input.Email, await passwords.Hash(input.Password), Role.Admin, StaffEmailTaken);
        log.Add("staff added", by.Email, ip, user.Email);
        return new StaffMember(user.Id, user.Email, user.Name, false);
    }

    /// <summary>Nobody can remove themselves, so one staff member always remains. Their sessions end with the account.</summary>
    public StaffMember RemoveStaff(User? by, long id, string ip)
    {
        ShopService.RequireAdmin(by);
        if (id == by!.Id) throw new ShopException(400, "You cannot remove yourself. Another staff member can.");
        return db.Transaction(() =>
        {
            // Two staff removing each other at the same moment: the second finds that they are gone.
            if (db.One($"SELECT id FROM users WHERE id = {by.Id} AND role = {Role.Admin}") is null)
                throw new ShopException(403, "Only shop staff can do that.");
            var row = db.One($"SELECT id, email, name, two_step_secret FROM users WHERE id = {id} AND role = {Role.Admin}")
                ?? throw new ShopException(404, "We could not find that staff member.");
            db.Run($"DELETE FROM users WHERE id = {id}");
            var member = ReadStaff(row);
            log.Add("staff removed", by.Email, ip, member.Email);
            return member;
        });
    }

    /// <summary>The Security page.</summary>
    public SecurityInfo Security(User? user, string captcha)
    {
        ShopService.RequireAdmin(user);
        return new SecurityInfo(HasTwoStep(user!.Id), captcha, log.Latest());
    }

    /// <summary>A new key for the authenticator app. It is kept for ten minutes, until the first code confirms it.</summary>
    public TwoStepOffer OfferTwoStep(User? user)
    {
        ShopService.RequireAdmin(user);
        if (HasTwoStep(user!.Id)) throw new ShopException(409, "Two-step sign-in is already on.");
        var secret = TwoStep.NewSecret();
        offers[user.Id] = (secret, Now + OfferLasts);
        var address = TwoStep.AppAddress(store.Settings().Name, user.Email, secret);
        return new TwoStepOffer(secret, QrCode.Encode(address).ToSvgDataUrl());
    }

    public void ConfirmTwoStep(User? user, string code, string ip)
    {
        ShopService.RequireAdmin(user);
        guard.Check(ip, user!.Email);
        if (!offers.TryGetValue(user.Id, out var offer) || offer.Until <= Now)
            throw new ShopException(400, "The setup took too long. Press Turn on to start again.");
        if (TwoStep.Match(offer.Secret, code, Now, 0) is not { } step)
        {
            guard.Fail(ip, user.Email);
            throw new ShopException(400, CodeFailed);
        }
        db.Run($"UPDATE users SET two_step_secret = {offer.Secret}, two_step_used = {step} WHERE id = {user.Id}");
        offers.TryRemove(user.Id, out _);
        log.Add("two-step turned on", user.Email, ip);
    }

    /// <summary>Turning it off takes a code too, so a session left open is not enough.</summary>
    public void StopTwoStep(User? user, string code, string ip)
    {
        ShopService.RequireAdmin(user);
        guard.Check(ip, user!.Email);
        var row = db.One($"SELECT two_step_secret, two_step_used FROM users WHERE id = {user.Id}");
        if (row?.TextOrNull("two_step_secret") is not { } secret) throw new ShopException(409, "Two-step sign-in is already off.");
        if (!UseCode(user.Id, secret, code, row.Long("two_step_used")))
        {
            guard.Fail(ip, user.Email);
            throw new ShopException(400, CodeFailed);
        }
        db.Run($"UPDATE users SET two_step_secret = NULL WHERE id = {user.Id}");
        log.Add("two-step turned off", user.Email, ip);
    }

    /// <summary>For staff who lost their phone: run on the server as two-step-off with their email.</summary>
    public static bool TurnOffTwoStep(Database db, SecurityLog log, string email)
    {
        var changed = db.Run($"UPDATE users SET two_step_secret = NULL WHERE email = {email} AND two_step_secret IS NOT NULL") == 1;
        if (changed) log.Add("two-step turned off", email, null, "By the two-step-off command on the server.");
        return changed;
    }

    /// <summary>Forgets sessions that have run out and setups nobody finished.</summary>
    public void Sweep()
    {
        db.Run($"DELETE FROM sessions WHERE expires_at <= {Now.ToUnixTimeSeconds()}");
        foreach (var (id, offer) in offers)
            if (offer.Until <= Now) offers.TryRemove(id, out _);
    }

    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// A code works once: its time step is saved only when it is later than the last one used, in one statement,
    /// so two requests with the same code cannot both pass.
    /// </summary>
    private bool UseCode(long userId, string secret, string code, long lastUsed) =>
        TwoStep.Match(secret, code, Now, lastUsed) is { } step
        && db.Run($"UPDATE users SET two_step_used = {step} WHERE id = {userId} AND two_step_used < {step}") == 1;

    private SignedIn StartSession(User user)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expires = Now + (user.Role == Role.Admin ? StaffSession : CustomerSession);
        db.Run($"INSERT INTO sessions (token_hash, user_id, expires_at) VALUES ({HashToken(token)}, {user.Id}, {expires.ToUnixTimeSeconds()})");
        return new SignedIn(user, token, expires);
    }

    private bool HasTwoStep(long userId) =>
        db.One($"SELECT two_step_secret FROM users WHERE id = {userId}")?.TextOrNull("two_step_secret") is not null;

    private string StoredHash(long userId) =>
        db.One($"SELECT password_hash FROM users WHERE id = {userId}")?.Text("password_hash") ?? throw new ShopException(401, "Sign in first.");

    private void RequireNewEmail(string email, string message)
    {
        if (db.One($"SELECT id FROM users WHERE email = {email}") is not null) throw new ShopException(409, message);
    }

    private User Insert(string name, string email, string hash, Role role, string taken)
    {
        try
        {
            var id = db.Insert($"INSERT INTO users (email, name, role, password_hash) VALUES ({email}, {name}, {role}, {hash})");
            return new User(id, email, name, role);
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        {
            // Another request made the same account a moment ago.
            throw new ShopException(409, taken);
        }
    }

    private static User ReadUser(Row row) => new(row.Long("id"), row.Text("email"), row.Text("name"), Json.Parse<Role>(row.Text("role")));

    private static StaffMember ReadStaff(Row row) =>
        new(row.Long("id"), row.Text("email"), row.Text("name"), row.TextOrNull("two_step_secret") is not null);
}
