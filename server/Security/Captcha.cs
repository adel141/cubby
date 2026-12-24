using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cubby.Shop;

namespace Cubby.Security;

/// <summary>
/// A robot check to solve: the shop's own puzzles ("box"), or Cloudflare Turnstile when its keys are set.
/// For the puzzles, the page finds for each puzzle i a number n where SHA-256("token:i:n") starts with Bits zero bits.
/// </summary>
public sealed record Challenge(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Token = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Puzzles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Bits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SiteKey = null);

/// <summary>
/// The server decides when a robot check is needed: new accounts, new orders, and sign-ins after wrong passwords.
/// An answer works once, for one purpose, for five minutes. The shop's own check makes bots work for each try;
/// it does not prove that someone is human. Turnstile is stronger.
/// </summary>
public sealed class Captcha(Settings settings, TimeProvider clock, IHttpClientFactory http)
{
    public static readonly string[] Purposes = ["checkout", "register", "sign-in"];
    public const int Puzzles = 8;
    public const int Bits = 14;
    public const string Failed = "Please do the robot check, then try again.";
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(5);
    private const int MostOpen = 100_000;
    private readonly ConcurrentDictionary<string, (string Purpose, DateTimeOffset Until)> open = new();

    public bool UsesTurnstile => settings.TurnstileSiteKey is not null && settings.TurnstileSecretKey is not null;

    /// <summary>"box" or "turnstile", for the Security page.</summary>
    public string Kind => UsesTurnstile ? "turnstile" : "box";

    public Challenge Ask(string purpose, string ip)
    {
        if (UsesTurnstile) return new Challenge("turnstile", SiteKey: settings.TurnstileSiteKey);
        if (open.Count >= MostOpen) throw new ShopException(503, "Many people are shopping right now. Please try again in a moment.");
        var token = Rules.NewToken();
        open[token] = (purpose, clock.GetUtcNow() + Lasts);
        return new Challenge("box", token, Puzzles, Bits);
    }

    /// <summary>Passes, or throws a 400 that asks the page for the robot check again.</summary>
    public async Task Check(string? answer, string purpose, string ip, CancellationToken cancel = default)
    {
        var passed = answer is not null && (UsesTurnstile ? await Turnstile(answer, purpose, ip, cancel) : Box(answer, purpose));
        if (!passed) throw new ShopException(400, Failed, "captcha");
    }

    /// <summary>Forgets puzzles nobody answered.</summary>
    public void Sweep()
    {
        var now = clock.GetUtcNow();
        foreach (var (token, asked) in open)
            if (asked.Until <= now) open.TryRemove(token, out _);
    }

    /// <summary>Whether a number solves one puzzle. The page does the same sum in robotCheck.ts.</summary>
    public static bool Solves(string token, int puzzle, string number)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{token}:{puzzle}:{number}"));
        return BitOperations.LeadingZeroCount(BinaryPrimitives.ReadUInt32BigEndian(hash)) >= Bits;
    }

    private bool Box(string answer, string purpose)
    {
        var parts = answer.Split('~');
        if (parts.Length != 2) return false;
        var token = parts[0];
        // The token is used up even by a wrong answer, so each one can be tried only once.
        if (!open.TryRemove(token, out var asked) || asked.Purpose != purpose || asked.Until <= clock.GetUtcNow()) return false;
        var numbers = parts[1].Split(',');
        if (numbers.Length != Puzzles) return false;
        for (var i = 0; i < Puzzles; i++)
            if (numbers[i].Length is 0 or > 12 || !numbers[i].All(char.IsAsciiDigit) || !Solves(token, i, numbers[i])) return false;
        return true;
    }

    /// <summary>Asks Cloudflare whether the answer is good. Not yet tried with real keys.</summary>
    private async Task<bool> Turnstile(string answer, string purpose, string ip, CancellationToken cancel)
    {
        var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(10);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["secret"] = settings.TurnstileSecretKey!,
            ["response"] = answer,
            ["remoteip"] = ip,
        });
        try
        {
            using var response = await client.PostAsync($"{Headers.Turnstile}/turnstile/v0/siteverify", form, cancel);
            using var reply = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancel), default, cancel);
            var root = reply.RootElement;
            return root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True
                && root.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String && action.GetString() == purpose;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException && !cancel.IsCancellationRequested)
        {
            throw new ShopException(503, "The robot check could not be reached. Please try again in a moment.");
        }
    }
}
