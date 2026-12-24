using System.Text.Json;
using Cubby.Data;
using Cubby.Shop;

namespace Cubby;

/// <summary>Fills a new database once: the sample products and coupon from core/seed.json, and the default settings.</summary>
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

    /// <summary>core/seed.json, built into the server.</summary>
    public static Seed ReadSeed()
    {
        using var stream = typeof(Setup).Assembly.GetManifestResourceStream("seed.json")
            ?? throw new InvalidOperationException("seed.json is missing from the build.");
        return JsonSerializer.Deserialize<Seed>(stream, Json.Options)
            ?? throw new InvalidOperationException("seed.json is empty.");
    }
}
