using System.Text.Json;
using Cubby.Data;
using Cubby.Payments;
using Cubby.Shop;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cubby.Tests;

/// <summary>A clock the tests move by hand.</summary>
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Pass(TimeSpan time) => Now += time;
}

/// <summary>A payment provider that answers what each test tells it to, and remembers what it was asked.</summary>
public sealed class StandIn(bool test = false) : IPaymentProvider
{
    public bool Test => test;
    public List<ReturnHint> Hints { get; } = [];
    public List<RefundRequest> Refunds { get; } = [];
    public List<StartRequest> Starts { get; } = [];
    public Func<PaymentResult> Answer { get; set; } = () => PaymentResult.Pending;
    public RefundOutcome RefundOutcome { get; set; } = RefundOutcome.Done;
    public bool StartFails { get; set; }

    /// <summary>How long Confirm takes, so that tests can send requests while one is being answered.</summary>
    public TimeSpan ConfirmTakes { get; set; }

    public Task<Started> Start(StartRequest request, CancellationToken cancel = default)
    {
        if (StartFails) throw new HttpRequestException("No answer from the provider");
        lock (Starts) Starts.Add(request);
        return Task.FromResult(new Started($"ref-{request.Id}", $"https://pay.example/{request.Id}"));
    }

    public async Task<PaymentResult> Confirm(string reference, ReturnHint hint, CancellationToken cancel = default)
    {
        lock (Hints) Hints.Add(hint);
        await Task.Yield();
        if (ConfirmTakes > TimeSpan.Zero) await Task.Delay(ConfirmTakes, cancel);
        return Answer();
    }

    public Task<RefundOutcome> Refund(RefundRequest request, CancellationToken cancel = default)
    {
        lock (Refunds) Refunds.Add(request);
        return Task.FromResult(RefundOutcome);
    }
}

/// <summary>A shop over a new database in memory, with the samples, an admin (id 1) and a shopper (id 2).</summary>
public sealed class TestShop : IDisposable
{
    public static readonly User Admin = new(1, "admin@example.com", "Shop admin", Role.Admin);
    public static readonly User Shopper = new(2, "shopper@example.com", "Rahim Uddin", Role.Customer);

    /// <summary>A shopper's address and the shop's return addresses, as the pay route makes them.</summary>
    public static readonly PaymentContext Context = new(
        "203.0.113.7",
        token => ($"https://shop.example/api/payments/{token}/return", $"https://shop.example/api/payments/{token}/cancel"));

    public Database Db { get; } = new(":memory:");
    public Store Store { get; }
    public ShopService Shop { get; }
    public TestClock Clock { get; } = new(new DateTimeOffset(2026, 3, 1, 6, 0, 0, TimeSpan.Zero));

    public TestShop(Dictionary<PaymentMethod, IPaymentProvider>? providers = null)
    {
        Store = new Store(Db);
        Setup.Prepare(Db, Store, NullLogger.Instance);
        foreach (var user in new[] { Admin, Shopper })
            Db.Run($"INSERT INTO users (id, email, name, role, password_hash) VALUES ({user.Id}, {user.Email}, {user.Name}, {user.Role}, {"-"})");
        Shop = new ShopService(Store, providers ?? new Dictionary<PaymentMethod, IPaymentProvider>(), Clock, NullLogger<ShopService>.Instance);
    }

    public Product Product(string slug) => Store.Products().First(p => p.Slug == slug);

    public Variant Colour(string slug, string name) => Product(slug).Variants.First(v => v.Name == name);

    public CartItem Item(string slug, string name, long qty = 1) => new(Colour(slug, name).Id, qty);

    public static OrderInput Order(
        CartItem[] items,
        PaymentMethod method = PaymentMethod.CashOnDelivery,
        string? coupon = null,
        string email = "shopper@example.com",
        Address? address = null) =>
        new(items, coupon, email, address ?? new Address("Rahim Uddin", "01712345678", "House 4, Road 2", "Dhanmondi", "Dhaka"), method, Rules.NewToken());

    public void Dispose() => Db.Dispose();

    public static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public static ShopException Fails(Action work, int status, string? message = null)
    {
        var error = Assert.Throws<ShopException>(work);
        Assert.Equal(status, error.Status);
        if (message is not null) Assert.Equal(message, error.Message);
        return error;
    }

    public static async Task<ShopException> FailsAsync(Func<Task> work, int status, string? message = null)
    {
        var error = await Assert.ThrowsAsync<ShopException>(work);
        Assert.Equal(status, error.Status);
        if (message is not null) Assert.Equal(message, error.Message);
        return error;
    }

    /// <summary>The folder that holds core/ and server/.</summary>
    public static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "core", "config.ts"))) return folder.FullName;
        throw new DirectoryNotFoundException("Could not find core/config.ts above the test program.");
    }
}
