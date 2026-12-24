using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Cubby.Accounts;

/// <summary>
/// Codes from an authenticator app (TOTP, RFC 6238: SHA-1, six digits, a new code every 30 seconds).
/// A code works once: each sign-in must use a later step than the last.
/// </summary>
public static class TwoStep
{
    private const int Period = 30;

    public static string NewSecret() => Base32(RandomNumberGenerator.GetBytes(20));

    /// <summary>The time step a moment falls in.</summary>
    public static long StepAt(DateTimeOffset at) => at.ToUnixTimeSeconds() / Period;

    public static string Code(string secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(FromBase32(secret), counter);
        var offset = hash[^1] & 0x0f;
        var number = (BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset)) & 0x7fffffff) % 1_000_000;
        return number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The step the code belongs to, if it is the code for now or for the step either side (phones' clocks drift),
    /// and later than the last step used. Null when it does not match.
    /// </summary>
    public static long? Match(string secret, string code, DateTimeOffset now, long lastUsed)
    {
        var step = StepAt(now);
        for (var candidate = step - 1; candidate <= step + 1; candidate++)
        {
            if (candidate <= lastUsed) continue;
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, candidate)), Encoding.ASCII.GetBytes(code)))
                return candidate;
        }
        return null;
    }

    /// <summary>The address authenticator apps read from the QR code.</summary>
    public static string AppAddress(string shopName, string email, string secret)
    {
        var label = Uri.EscapeDataString($"{shopName}:{email}");
        return $"otpauth://totp/{label}?secret={secret}&issuer={Uri.EscapeDataString(shopName)}&algorithm=SHA1&digits=6&period={Period}";
    }

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Base32(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }

    public static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.TrimEnd('=').ToUpperInvariant())
        {
            var value = Alphabet.IndexOf(c);
            if (value < 0) throw new FormatException("Not base32");
            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return [.. bytes];
    }
}
