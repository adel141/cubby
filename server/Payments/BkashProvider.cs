using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cubby.Data;
using Cubby.Shop;
using static Cubby.Payments.Answers;

namespace Cubby.Payments;

/// <summary>What bKash gives a merchant for Tokenized Checkout.</summary>
public sealed record BkashKeys(string AppKey, string AppSecret, string Username, string Password);

/// <summary>
/// bKash Tokenized Checkout, without an agreement: the shopper pays on bKash's page each time.
/// bKash takes the money when execute is called. It is called only when the shopper came back with success while the
/// order still waits, and never twice for one payment: when its answer is lost, the payment is queried instead.
/// The request formats come from open-source client libraries, not bKash's own documents, and have run only against
/// the stand-in in ProviderTests. Try them with sandbox keys before going live.
/// </summary>
public sealed class BkashProvider(BkashKeys keys, Uri baseUrl, HttpClient http, Database db, TimeProvider clock) : IPaymentProvider
{
    public const string SandboxUrl = "https://tokenized.sandbox.bka.sh/v1.2.0-beta/";
    public const string LiveUrl = "https://tokenized.pay.bka.sh/v1.2.0-beta/";

    /// <summary>The row in provider_tokens. bKash limits how often a shop may sign in, so the token outlives restarts.</summary>
    private const string TokenName = "bkash";

    /// <summary>A token this close to its end is renewed first, so it cannot run out in the middle of a payment.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    /// <summary>How long a refresh token is used before signing in afresh. A refused refresh also signs in afresh.</summary>
    private static readonly TimeSpan RefreshLasts = TimeSpan.FromDays(28);

    private readonly SemaphoreSlim signingIn = new(1, 1);

    /// <summary>The payments execute was called for. It is never called twice for one.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> executed = new(StringComparer.Ordinal);

    public bool Test => false;

    private DateTimeOffset Now => clock.GetUtcNow();

    public async Task<Started> Start(StartRequest request, CancellationToken cancel = default)
    {
        var answer = await Call("tokenized/checkout/create", new()
        {
            ["mode"] = "0011",
            ["payerReference"] = request.Customer.Phone,
            ["callbackURL"] = request.ReturnUrl,
            ["amount"] = Amount(request.Cents),
            ["currency"] = Config.Currency,
            ["intent"] = "sale",
            ["merchantInvoiceNumber"] = request.Id,
        }, "create", cancel);
        return new Started(Field(answer, "paymentID", "bKash create"), Field(answer, "bkashURL", "bKash create"));
    }

    public async Task<PaymentResult> Confirm(string reference, ReturnHint hint, CancellationToken cancel = default)
    {
        var state = await Query(reference, cancel);
        if (state.State != PaymentState.Pending || hint == ReturnHint.None) return state;
        // The shopper left bKash's page without paying. Without execute no money moved, and none will.
        if (hint == ReturnHint.Failed) return PaymentResult.Failed;
        if (!FirstExecute(reference)) return state;
        var answer = await Call("tokenized/checkout/execute", new() { ["paymentID"] = reference }, "execute", cancel, check: false);
        if (Completed(answer) is { } paid) return paid;
        // bKash refused, perhaps because an earlier execute went through: ask what became of the payment.
        var after = await Query(reference, cancel);
        return after.State == PaymentState.Paid ? after : PaymentResult.Failed;
    }

    public async Task<RefundOutcome> Refund(RefundRequest request, CancellationToken cancel = default)
    {
        if (request.Reference is null || request.TransactionId is null)
            throw new ProviderException("A bKash refund needs the payment's id and its transaction id.");
        var answer = await Call("tokenized/checkout/payment/refund", new()
        {
            ["paymentID"] = request.Reference,
            ["trxID"] = request.TransactionId,
            ["amount"] = Amount(request.Cents),
            ["sku"] = "order",
            ["reason"] = "Refund",
        }, "refund", cancel);
        return Text(answer, "transactionStatus") == "Completed"
            ? RefundOutcome.Done
            : throw new ProviderException($"bKash refund answered {Text(answer, "transactionStatus") ?? "without a status"}.");
    }

    /// <summary>Asks what became of a payment. Asking moves no money.</summary>
    private async Task<PaymentResult> Query(string reference, CancellationToken cancel)
    {
        var answer = await Call("tokenized/checkout/payment/status", new() { ["paymentID"] = reference }, "query", cancel);
        if (Completed(answer) is { } paid) return paid;
        return Text(answer, "transactionStatus") is "Failed" or "Cancelled" or "Expired" or "Declined"
            ? PaymentResult.Failed
            : PaymentResult.Pending;
    }

    private static PaymentResult? Completed(JsonElement answer) =>
        Succeeded(answer) && Text(answer, "transactionStatus") == "Completed" && Text(answer, "trxID") is { Length: > 0 } transaction
            ? PaymentResult.Paid(transaction, Cents(Field(answer, "amount", "bKash")))
            : null;

    /// <summary>True only the first time for a payment. Those older than two days are forgotten: the shop gives up on a payment after one.</summary>
    private bool FirstExecute(string reference)
    {
        foreach (var (old, at) in executed)
            if (Now - at > TimeSpan.FromDays(2)) executed.TryRemove(old, out _);
        return executed.TryAdd(reference, Now);
    }

    private async Task<JsonElement> Call(string path, Dictionary<string, string> body, string step, CancellationToken cancel, bool check = true)
    {
        var token = await IdToken(cancel);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, path)) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("Authorization", token);
        request.Headers.TryAddWithoutValidation("X-APP-Key", keys.AppKey);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, cancel);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // The token was refused, so the next call signs in afresh.
            db.Run($"DELETE FROM provider_tokens WHERE name = {TokenName}");
            throw new ProviderException($"bKash refused the shop's token at {step}.");
        }
        if (!response.IsSuccessStatusCode) throw new ProviderException($"bKash {step} answered HTTP {(int)response.StatusCode}.");
        var answer = await Read(response, $"bKash {step}", cancel);
        if (check && !Succeeded(answer)) throw new ProviderException($"bKash {step} answered {Status(answer)}.");
        return answer;
    }

    private static bool Succeeded(JsonElement answer) => Text(answer, "statusCode") == "0000";

    /// <summary>bKash's code and message, such as "2001 Invalid App Key". They hold no keys.</summary>
    private static string Status(JsonElement answer) =>
        $"{Text(answer, "statusCode") ?? Text(answer, "errorCode") ?? "no status"} {Text(answer, "statusMessage") ?? Text(answer, "errorMessage")}".Trim();

    private sealed record Token(string Id, string Refresh, long RefreshUntil);

    /// <summary>The token for the calls: the stored one, renewed, or a new sign-in. One renewal runs at a time.</summary>
    private async Task<string> IdToken(CancellationToken cancel)
    {
        if (Stored() is { Fresh: true } stored) return stored.Token.Id;
        await signingIn.WaitAsync(cancel);
        try
        {
            var current = Stored();
            if (current is { Fresh: true }) return current.Value.Token.Id;
            var old = current?.Token;
            var renewed = old is not null && old.RefreshUntil > (Now + Margin).ToUnixTimeSeconds() ? await Renew(old, cancel) : null;
            var (token, lasts) = renewed ?? (await Renew(null, cancel))!.Value;
            var value = Json.Write(token);
            var expires = (Now + lasts).ToUnixTimeSeconds();
            db.Run($"""
                INSERT INTO provider_tokens (name, value, expires_at) VALUES ({TokenName}, {value}, {expires})
                ON CONFLICT (name) DO UPDATE SET value = excluded.value, expires_at = excluded.expires_at
                """);
            return token.Id;
        }
        finally
        {
            signingIn.Release();
        }
    }

    private (Token Token, bool Fresh)? Stored()
    {
        var row = db.One($"SELECT value, expires_at FROM provider_tokens WHERE name = {TokenName}");
        if (row is null) return null;
        return (Json.Read<Token>(row.Text("value")), row.Long("expires_at") > (Now + Margin).ToUnixTimeSeconds());
    }

    /// <summary>Signs in with the keys, or renews with the refresh token. A refused renewal gives null, and the caller signs in afresh.</summary>
    private async Task<(Token Token, TimeSpan Lasts)?> Renew(Token? old, CancellationToken cancel)
    {
        var body = new Dictionary<string, string> { ["app_key"] = keys.AppKey, ["app_secret"] = keys.AppSecret };
        if (old is not null) body["refresh_token"] = old.Refresh;
        var path = old is null ? "tokenized/checkout/token/grant" : "tokenized/checkout/token/refresh";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, path)) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("username", keys.Username);
        request.Headers.TryAddWithoutValidation("password", keys.Password);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, cancel);
        var answer = response.IsSuccessStatusCode ? await Read(response, "bKash sign-in", cancel) : default;
        if (Text(answer, "id_token") is not { Length: > 0 } id)
            return old is not null
                ? null
                : throw new ProviderException($"bKash refused the shop's sign-in: {(response.IsSuccessStatusCode ? Status(answer) : $"HTTP {(int)response.StatusCode}")}.");
        var lasts = long.TryParse(Text(answer, "expires_in"), out var seconds) && seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromHours(1);
        var refresh = Text(answer, "refresh_token");
        var token = old is null
            ? new Token(id, refresh ?? "", (Now + RefreshLasts).ToUnixTimeSeconds())
            : old with { Id = id, Refresh = refresh ?? old.Refresh };
        return (token, lasts);
    }
}
