using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Cubby.Shop;

namespace Cubby.Accounts;

/// <summary>
/// Slow password hashes (PBKDF2 with SHA-256), worked out a few at a time, so a flood of sign-ins cannot take the
/// whole processor. When all places are busy, a sign-in is asked to try again; shopping goes on.
/// </summary>
public sealed class Passwords(Settings settings)
{
    private static readonly TimeSpan WaitForPlace = TimeSpan.FromSeconds(3);
    private readonly SemaphoreSlim places = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
    private readonly Lazy<string> dummy = new(() => Make("a password nobody has", settings.PasswordIterations));

    /// <summary>A hash to check against when there is no account, so a failure takes the same time either way.</summary>
    public string Dummy => dummy.Value;

    public Task<string> Hash(string password) => Slowly(() => Make(password, settings.PasswordIterations));

    /// <summary>For the first admin, made before the server takes requests.</summary>
    public string HashNow(string password) => Make(password, settings.PasswordIterations);

    public Task<bool> Matches(string password, string stored) => Slowly(() => Check(password, stored));

    private async Task<T> Slowly<T>(Func<T> work)
    {
        if (!await places.WaitAsync(WaitForPlace))
            throw new ShopException(503, "Many people are signing in right now. Please try again in a moment.");
        try
        {
            return await Task.Run(work);
        }
        finally
        {
            places.Release();
        }
    }

    private static string Make(string password, int iterations)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${iterations.ToString(CultureInfo.InvariantCulture)}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    private static bool Check(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts is not ["pbkdf2-sha256", var rounds, var saltText, var hashText]) return false;
        var iterations = int.Parse(rounds, CultureInfo.InvariantCulture);
        var expected = Convert.FromBase64String(hashText);
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Convert.FromBase64String(saltText), iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>Passwords that the first guesses of any attack would find.</summary>
    public static string? TooEasy(string password, string email)
    {
        var plain = password.Trim().ToLowerInvariant();
        var name = email.Split('@')[0].ToLowerInvariant();
        var easy = Common.Contains(plain)
            || plain.Distinct().Count() <= 3
            || (name.Length >= 4 && plain.Contains(name, StringComparison.Ordinal))
            || plain.Contains("cubby", StringComparison.Ordinal)
            || IsRun(plain);
        return easy ? "That password is too easy to guess. Try a few words that only you would put together." : null;
    }

    private static bool IsRun(string text) =>
        text.Length > 0 && Enumerable.Range(1, text.Length - 1).All(i => text[i] - text[i - 1] == 1)
        || "0123456789012345678901234567890".Contains(text, StringComparison.Ordinal)
        || "qwertyuiopasdfghjklzxcvbnm".Contains(text, StringComparison.Ordinal);

    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "1234567890", "12345678910", "0123456789", "1234512345", "1122334455", "1111111111", "0000000000",
        "password12", "password123", "password1234", "passw0rd123", "p@ssword123", "qwertyuiop", "qwerty1234",
        "qwerty12345", "1q2w3e4r5t", "1qaz2wsx3edc", "zaq12wsxcde", "iloveyou12", "iloveyou123", "abcdefghij",
        "abcd123456", "abc1234567", "bangladesh", "bangladesh1", "bangladesh123", "dhaka12345", "dhaka123456",
        "letmein123", "welcome123", "welcome1234", "football123", "baseball123", "princess123", "sunshine123",
        "superman123", "starwars123", "dragon1234", "monkey1234", "shadow1234", "master1234", "computer123",
        "admin12345", "administrator", "changeme123", "trustno1234", "whatever123", "pakistan123", "india12345",
        "asdfghjkl1", "asdfghjkl123", "1234qwer", "q1w2e3r4t5", "michael123", "jennifer123", "loveyou123",
    };
}
