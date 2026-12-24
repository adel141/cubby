using Cubby.Data;
using Cubby.Shop;

namespace Cubby.Payments;

/// <summary>
/// Connects the ways to pay. A provider with keys in .env is the real one: its sandbox, or the live service when
/// PAYMENTS_LIVE=true. Without keys, development gets the pretend provider, and production does not offer it at all.
/// </summary>
public static class Providers
{
    public static Dictionary<PaymentMethod, IPaymentProvider> Connect(Settings settings, HttpClient http, Database db, TimeProvider clock)
    {
        var connected = new Dictionary<PaymentMethod, IPaymentProvider>();
        if (AllOrNone("bKash", ("BKASH_APP_KEY", settings.BkashAppKey), ("BKASH_APP_SECRET", settings.BkashAppSecret),
                ("BKASH_USERNAME", settings.BkashUsername), ("BKASH_PASSWORD", settings.BkashPassword)) is [var appKey, var appSecret, var username, var password])
        {
            var address = settings.BkashUrl ?? (settings.PaymentsLive ? BkashProvider.LiveUrl : BkashProvider.SandboxUrl);
            connected[PaymentMethod.Bkash] = new BkashProvider(new BkashKeys(appKey, appSecret, username, password), new Uri(address), http, db, clock);
        }
        if (AllOrNone("Nagad", ("NAGAD_MERCHANT_ID", settings.NagadMerchantId), ("NAGAD_PUBLIC_KEY", settings.NagadPublicKey),
                ("NAGAD_PRIVATE_KEY", settings.NagadPrivateKey)) is [var merchantId, var nagadKey, var privateKey])
        {
            var address = settings.NagadUrl ?? (settings.PaymentsLive ? NagadProvider.LiveUrl : NagadProvider.SandboxUrl);
            connected[PaymentMethod.Nagad] = new NagadProvider(new NagadKeys(merchantId, nagadKey, privateKey), new Uri(address), http, clock);
        }
        if (settings.Development)
        {
            // One pretend provider stands in for both, as in core/testProvider.ts.
            var test = new TestProvider();
            connected.TryAdd(PaymentMethod.Bkash, test);
            connected.TryAdd(PaymentMethod.Nagad, test);
        }
        return connected;
    }

    /// <summary>The client the providers share. Its connections are renewed every few minutes, so a changed address is noticed.</summary>
    public static HttpClient Client() => new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    /// <summary>What the server says at the start about each way to pay. No key is written.</summary>
    public static IEnumerable<string> Describe(IReadOnlyDictionary<PaymentMethod, IPaymentProvider> connected, Settings settings) =>
        new[] { (PaymentMethod.Bkash, "bKash"), (PaymentMethod.Nagad, "Nagad") }.Select(pair =>
        {
            var (method, name) = pair;
            if (!connected.TryGetValue(method, out var provider)) return $"{name} is not offered, as .env has no keys for it.";
            if (provider.Test) return $"{name} opens the pretend payment page, as .env has no keys for it. No money moves.";
            return settings.PaymentsLive ? $"{name} takes real money." : $"{name} uses its sandbox, so no real money moves. PAYMENTS_LIVE=true takes real money.";
        });

    /// <summary>The keys of a provider, or null when none is set. Some but not all is a mistake, so the server does not start.</summary>
    private static string[]? AllOrNone(string provider, params (string Name, string? Value)[] keys)
    {
        var missing = keys.Where(key => key.Value is null).Select(key => key.Name).ToList();
        if (missing.Count == keys.Length) return null;
        if (missing.Count > 0)
            throw new InvalidOperationException(
                $"{provider} needs {string.Join(", ", keys.Select(key => key.Name))} in .env together. Missing: {string.Join(", ", missing)}.");
        return [.. keys.Select(key => key.Value!)];
    }
}
