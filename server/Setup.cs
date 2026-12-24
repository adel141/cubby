using System.Security.Cryptography;
using System.Text.Json;
using Cubby.Accounts;
using Cubby.Data;
using Cubby.Shop;

namespace Cubby;

/// <summary>
/// Fills a new database once: the sample products and coupon from core/seed.json, and the default settings.
/// Makes the first staff account when there is none.
/// </summary>
public static class Setup
{
    public sealed record Seed(ProductInput[] Products, Coupon[] Coupons);

    public static void Prepare(Database db, Store store, ILogger log)
    {
        if (!db.Created) return;
        var seed = ReadSeed();
        store.Transaction(() =>
        {
            foreach (var product in seed.Products) store.SaveProduct(product);
            foreach (var coupon in seed.Coupons) store.SaveCoupon(coupon);
            store.SaveSettings(new ShopSettings());
        });
        log.LogInformation("Made a new database with {Count} sample products", seed.Products.Length);
    }

    /// <summary>
    /// The first staff account, from ADMIN_EMAIL and ADMIN_PASSWORD in .env. Without ADMIN_PASSWORD a password is made
    /// up and printed once, on the console only, never to the log.
    /// </summary>
    public static void FirstAdmin(Database db, Passwords passwords, Settings settings, TextWriter console)
    {
        if (db.One($"SELECT id FROM users WHERE role = {Role.Admin} LIMIT 1") is not null) return;
        var email = settings.AdminEmail;
        if (db.One($"SELECT id FROM users WHERE email = {email}") is not null)
            throw new InvalidOperationException($"{email} already belongs to a customer account. Set ADMIN_EMAIL in .env to another address.");

        var password = settings.AdminPassword;
        if (password is not null)
        {
            if (password.Length < 10) throw new InvalidOperationException("ADMIN_PASSWORD in .env must have at least 10 characters.");
            if (Passwords.TooEasy(password, email) is not null) throw new InvalidOperationException("ADMIN_PASSWORD in .env is too easy to guess. Choose another.");
        }
        var made = password ?? MakePassword();
        db.Run($"INSERT INTO users (email, name, role, password_hash) VALUES ({email}, {"Shop admin"}, {Role.Admin}, {passwords.HashNow(made)})");

        console.WriteLine();
        console.WriteLine("Staff sign-in for the new shop:");
        console.WriteLine($"  Email:    {email}");
        console.WriteLine(password is null ? $"  Password: {made}" : "  Password: the one in ADMIN_PASSWORD");
        if (password is null) console.WriteLine("This is shown only once. Sign in and change it on the Security page.");
        console.WriteLine();
    }

    /// <summary>Four groups of five letters and digits that are hard to confuse: about 100 bits.</summary>
    private static string MakePassword()
    {
        const string letters = "abcdefghjkmnpqrstuvwxyz23456789";
        return string.Join('-', Enumerable.Range(0, 4).Select(_ => new string([.. Enumerable.Range(0, 5).Select(_ => letters[RandomNumberGenerator.GetInt32(letters.Length)])])));
    }

    /// <summary>core/seed.json, built into the server.</summary>
    public static Seed ReadSeed()
    {
        using var stream = typeof(Setup).Assembly.GetManifestResourceStream("seed.json")
            ?? throw new InvalidOperationException("seed.json is missing from the build.");
        return JsonSerializer.Deserialize<Seed>(stream, Json.Options)
            ?? throw new InvalidOperationException("seed.json is empty.");
    }
}
