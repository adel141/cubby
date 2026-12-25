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
/// The requests follow bKash's v2 documents at developer.bka.sh, and have run only against the stand-in in
/// ProviderTests. Try them with sandbox keys from bKash before going live.
/// </summary>
public sealed class BkashProvider(BkashKeys keys, Uri baseUrl, HttpClient http, Database db, TimeProvider clock) : IPaymentProvider
{
    public const string SandboxUrl = "https://tokenized.sandbox.bka.sh/v2/";

    /// <summary>bKash's documents give live addresses as https://(service).pay.bka.sh. Check it with bKash when they send the live keys.</summary>
    public const string LiveUrl = "https://tokenized.pay.bka.sh/v2/";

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
        var answer = await Call("tokenized-checkout/payment/create", new()
        {
            // bKash fills in the wallet number on its page.
            ["payerReference"] = request.Customer.Phone,
            ["callbackURL"] = request.ReturnUrl,
            ["amount"] = Amount(request.Cents),
            ["currency"] = Config.Currency,
            ["intent"] = "sale",
            ["merchantInvoiceNumber"] = request.Id,
        }, "create", cancel);
        return new Started(Field(answer, "paymentId", "bKash create"), Field(answer, "bkashURL", "bKash create"));
    }

    public async Task<PaymentResult> Confirm(string reference, ReturnHint hint, CancellationToken cancel = default)
    {
        var state = await Query(reference, cancel);
        if (state.State != PaymentState.Pending || hint == ReturnHint.None) return state;
        // The shopper left bKash's page without paying. Without execute no money moved, and none will.
        if (hint == ReturnHint.Failed) return PaymentResult.Failed;
        if (!FirstExecute(reference)) return state;
        var answer = await Call("tokenized-checkout/payment/execute", new() { ["paymentId"] = reference }, "execute", cancel, check: false);
        if (Completed(answer) is { } paid) return paid;
        // bKash refused, perhaps because an earlier execute went through: ask what became of the payment.
        var after = await Query(reference, cancel);
        return after.State == PaymentState.Paid ? after : PaymentResult.Failed;
    }

    public async Task<RefundOutcome> Refund(RefundRequest request, CancellationToken cancel = default)
    {
        if (request.Reference is null || request.TransactionId is null)
            throw new ProviderException("A bKash refund needs the payment's id and its transaction id.");
        // bKash refuses more than what is left to refund, so a refund cannot be sent twice.
        var answer = await Call("tokenized-checkout/refund/payment/transaction", new()
        {
            ["paymentId"] = request.Reference,
            ["trxId"] = request.TransactionId,
            ["refundAmount"] = Amount(request.Cents),
            ["sku"] = "order",
            ["reason"] = "Refund",
        }, "refund", cancel);
        return Text(answer, "refundTransactionStatus") == "Completed"
            ? RefundOutcome.Done
            : throw new ProviderException($"bKash refund answered {Text(answer, "refundTransactionStatus") ?? "without a status"}.");
    }

    /// <summary>Asks what became of a payment. Asking moves no money.</summary>
    private async Task<PaymentResult> Query(string reference, CancellationToken cancel)
    {
        var answer = await Call("tokenized-checkout/query/payment", new() { ["paymentId"] = reference }, "query", cancel);
        if (Completed(answer) is { } paid) return paid;
        // bKash documents "Initiated" for a payment not yet made, cancelled or failed alike. Without execute, no money moves.
        return Text(answer, "transactionStatus") is "Failed" or "Cancelled" or "Expired" or "Declined"
            ? PaymentResult.Failed
            : PaymentResult.Pending;
    }

    private static PaymentResult? Completed(JsonElement answer) =>
        Refusal(answer) is null && Text(answer, "transactionStatus") == "Completed" && Text(answer, "trxId") is { Length: > 0 } transaction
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
        // bKash's samples send the token as it came, without "Bearer".
        request.Headers.TryAddWithoutValidation("Authorization", token);
        request.Headers.TryAddWithoutValidation("X-App-Key", keys.AppKey);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, cancel);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw TokenRefused(step);
        var answer = await Read(response, $"bKash {step}", cancel);
        if (Refusal(answer) is { } refusal)
        {
            if (refusal.Contains("token", StringComparison.OrdinalIgnoreCase)) throw TokenRefused(step);
            if (check) throw new ProviderException($"bKash {step} answered {refusal}.");
        }
        else if (!response.IsSuccessStatusCode) throw new ProviderException($"bKash {step} answered HTTP {(int)response.StatusCode}.");
        return answer;
    }

    /// <summary>The token was refused, so the next call signs in afresh.</summary>
    private ProviderException TokenRefused(string step)
    {
        db.Run($"DELETE FROM provider_tokens WHERE name = {TokenName}");
        return new ProviderException($"bKash refused the shop's token at {step}.");
    }

    /// <summary>
    /// bKash's code and message when it refused, such as "2001 Invalid App Key", or null when it did not. Payments answer
    /// with externalCode and errorMessageEn, sign-in with statusCode and statusMessage. They hold no keys.
    /// </summary>
    private static string? Refusal(JsonElement answer)
    {
        var code = Text(answer, "externalCode") ?? Text(answer, "errorCode") ?? (Text(answer, "statusCode") is { } status and not "0000" ? status : null);
        var message = Text(answer, "errorMessageEn") ?? Text(answer, "errorMessage") ?? (code is null ? null : Text(answer, "statusMessage"));
        return code is null && message is null ? null : $"{code ?? "no code"} {message}".Trim();
    }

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
        var path = old is null ? "tokenized-checkout/auth/grant-token" : "tokenized-checkout/auth/refresh-token";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, path)) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("username", keys.Username);
        request.Headers.TryAddWithoutValidation("password", keys.Password);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, cancel);
        var answer = response.IsSuccessStatusCode ? await Read(response, "bKash sign-in", cancel) : default;
        if (Text(answer, "id_token") is not { Length: > 0 } id)
            return old is not null
                ? null
                : throw new ProviderException($"bKash refused the shop's sign-in: {Refusal(answer) ?? $"HTTP {(int)response.StatusCode}"}.");
        var lasts = long.TryParse(Text(answer, "expires_in"), out var seconds) && seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromHours(1);
        var refresh = Text(answer, "refresh_token");
        var token = old is null
            ? new Token(id, refresh ?? "", (Now + RefreshLasts).ToUnixTimeSeconds())
            : old with { Id = id, Refresh = refresh ?? old.Refresh };
        return (token, lasts);
    }
}
