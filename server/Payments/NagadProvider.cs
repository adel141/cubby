using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Cubby.Payments.Answers;

namespace Cubby.Payments;

/// <summary>What Nagad gives a merchant, and the shop's own private key, whose public half Nagad has.</summary>
public sealed record NagadKeys(string MerchantId, string NagadPublicKey, string PrivateKey);

/// <summary>
/// Nagad online payment. Nagad takes the money on its own page, so Confirm only asks. Nagad has no refund call here:
/// a refund stays "refund due" in the admin until staff send it from Nagad's merchant panel and mark it done.
/// What the shop sends is encrypted with Nagad's public key and signed with the shop's private key. What Nagad sends
/// back is opened with the shop's key, and its signature is checked with Nagad's.
/// The request formats come from open-source client libraries, not Nagad's own documents, and have run only against
/// the stand-in in ProviderTests. Try them with sandbox keys before going live.
/// </summary>
public sealed class NagadProvider : IPaymentProvider
{
    public const string SandboxUrl = "http://sandbox.mynagad.com:10080/remote-payment-gateway-1.0/api/dfs/";
    public const string LiveUrl = "https://api.mynagad.com/api/dfs/";

    private readonly string merchantId;
    private readonly RSA nagad;
    private readonly RSA shop;
    private readonly Uri baseUrl;
    private readonly HttpClient http;
    private readonly TimeProvider clock;

    public NagadProvider(NagadKeys keys, Uri baseUrl, HttpClient http, TimeProvider clock)
    {
        merchantId = keys.MerchantId;
        nagad = ReadKey(keys.NagadPublicKey, "NAGAD_PUBLIC_KEY", isPrivate: false);
        shop = ReadKey(keys.PrivateKey, "NAGAD_PRIVATE_KEY", isPrivate: true);
        this.baseUrl = baseUrl;
        this.http = http;
        this.clock = clock;
    }

    public bool Test => false;

    public async Task<Started> Start(StartRequest request, CancellationToken cancel = default)
    {
        // Nagad's clock is Bangladesh time.
        var dateTime = clock.GetUtcNow().ToOffset(TimeSpan.FromHours(6)).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var initialize = new Dictionary<string, string> { ["dateTime"] = dateTime };
        Seal(initialize, new { merchantId, datetime = dateTime, orderId = request.Id, challenge = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20)) });
        var opened = Open(
            await Send(HttpMethod.Post, $"check-out/initialize/{Uri.EscapeDataString(merchantId)}/{Uri.EscapeDataString(request.Id)}?locale=EN", initialize, request.Ip, "initialize", cancel),
            "initialize");
        var reference = Field(opened, "paymentReferenceId", "Nagad initialize");

        var complete = new Dictionary<string, string> { ["merchantCallbackURL"] = request.ReturnUrl };
        Seal(complete, new
        {
            merchantId,
            orderId = request.Id,
            currencyCode = "050",
            amount = Amount(request.Cents),
            challenge = Field(opened, "challenge", "Nagad initialize"),
        });
        var completed = await Send(HttpMethod.Post, $"check-out/complete/{Uri.EscapeDataString(reference)}", complete, request.Ip, "complete", cancel);
        if (Text(completed, "status") != "Success")
            throw new ProviderException($"Nagad complete answered {Text(completed, "status") ?? Text(completed, "message") ?? "without a status"}.");
        return new Started(reference, Field(completed, "callBackUrl", "Nagad complete"));
    }

    public async Task<PaymentResult> Confirm(string reference, ReturnHint hint, CancellationToken cancel = default)
    {
        var answer = await Send(HttpMethod.Get, $"verify/payment/{Uri.EscapeDataString(reference)}", null, null, "verify", cancel);
        return Text(answer, "status") switch
        {
            "Success" => PaymentResult.Paid(
                Text(answer, "issuerPaymentRefNo") is { Length: > 0 } transaction ? transaction : reference,
                Cents(Field(answer, "amount", "Nagad verify"))),
            "Aborted" or "Failed" or "Cancelled" or "Declined" or "Expired" => PaymentResult.Failed,
            _ => PaymentResult.Pending,
        };
    }

    /// <summary>Staff refund Nagad payments in Nagad's merchant panel, then press "Mark refunded".</summary>
    public Task<RefundOutcome> Refund(RefundRequest request, CancellationToken cancel = default) => Task.FromResult(RefundOutcome.Manual);

    private async Task<JsonElement> Send(HttpMethod method, string path, Dictionary<string, string>? body, string? ip, string step, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, new Uri(baseUrl, path));
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.TryAddWithoutValidation("X-KM-Api-Version", "v-0.2.0");
        request.Headers.TryAddWithoutValidation("X-KM-Client-Type", "PC_WEB");
        // Nagad asks for the shopper's address when a payment starts.
        if (ip is not null) request.Headers.TryAddWithoutValidation("X-KM-IP-V4", ip);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode)
        {
            var reason = response.Content.Headers.ContentType?.MediaType == "application/json"
                ? Text(await Read(response, $"Nagad {step}", cancel), "message")
                : null;
            throw new ProviderException($"Nagad {step} answered HTTP {(int)response.StatusCode}{(reason is null ? "" : $": {reason}")}.");
        }
        return await Read(response, $"Nagad {step}", cancel);
    }

    /// <summary>Adds what Nagad wants hidden: encrypted for Nagad, and signed by the shop.</summary>
    private void Seal(Dictionary<string, string> body, object hidden)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(hidden);
        body["sensitiveData"] = Convert.ToBase64String(nagad.Encrypt(plain, RSAEncryptionPadding.Pkcs1));
        body["signature"] = Convert.ToBase64String(shop.SignData(plain, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    /// <summary>What Nagad hid in its answer, once its signature is found to be Nagad's.</summary>
    private JsonElement Open(JsonElement answer, string step)
    {
        if (Text(answer, "sensitiveData") is not { } hidden || Text(answer, "signature") is not { } signature)
            throw new ProviderException($"Nagad {step} answered {Text(answer, "message") ?? Text(answer, "reason") ?? "without its data"}.");
        byte[] plain;
        try
        {
            var data = Convert.FromBase64String(hidden);
            var block = shop.KeySize / 8;
            using var opened = new MemoryStream();
            for (var at = 0; at < data.Length; at += block)
                opened.Write(shop.Decrypt(data[at..Math.Min(at + block, data.Length)], RSAEncryptionPadding.Pkcs1));
            plain = opened.ToArray();
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            throw new ProviderException($"Nagad {step} answer could not be opened with the shop's private key.");
        }
        bool genuine;
        try
        {
            genuine = nagad.VerifyData(plain, Convert.FromBase64String(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (FormatException)
        {
            genuine = false;
        }
        if (!genuine) throw new ProviderException($"Nagad {step} answer was not signed with Nagad's key.");
        try
        {
            using var document = JsonDocument.Parse(plain);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ProviderException($"Nagad {step} answer held something that is not JSON.");
        }
    }

    /// <summary>A key from .env: PEM text, with real line breaks or written as \n, or its base64 body on one line.</summary>
    private static RSA ReadKey(string text, string name, bool isPrivate)
    {
        var rsa = RSA.Create();
        try
        {
            var key = text.Replace("\\n", "\n", StringComparison.Ordinal).Trim();
            if (key.Contains("-----BEGIN", StringComparison.Ordinal))
            {
                rsa.ImportFromPem(key);
            }
            else
            {
                var bytes = Convert.FromBase64String(string.Concat(key.Where(c => !char.IsWhiteSpace(c))));
                try
                {
                    if (isPrivate) rsa.ImportPkcs8PrivateKey(bytes, out _);
                    else rsa.ImportSubjectPublicKeyInfo(bytes, out _);
                }
                catch (CryptographicException)
                {
                    if (isPrivate) rsa.ImportRSAPrivateKey(bytes, out _);
                    else rsa.ImportRSAPublicKey(bytes, out _);
                }
            }
            // A public key where the private one belongs fails here, at the start, not at the first payment.
            if (isPrivate) rsa.SignData([0], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return rsa;
        }
        catch (Exception error) when (error is CryptographicException or FormatException or ArgumentException)
        {
            rsa.Dispose();
            throw new InvalidOperationException($"{name} in .env could not be read as {(isPrivate ? "a private" : "a public")} RSA key. Put in the PEM text, or its base64 body on one line.");
        }
    }
}
