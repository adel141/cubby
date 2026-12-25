using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Cubby.Data;
using Cubby.Payments;
using Cubby.Shop;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cubby.Tests;

/// <summary>
/// bKash and Nagad against stand-ins. bKash's answers as its v2 documents at developer.bka.sh show them, Nagad's as
/// open-source client libraries describe it. Passing here does not show that the real sandboxes agree: try them with
/// sandbox keys before going live.
/// </summary>
public sealed class ProviderTests : IDisposable
{
    private readonly TestClock clock = new(new DateTimeOffset(2026, 3, 1, 6, 0, 0, TimeSpan.Zero));
    private readonly HttpClient http = Providers.Client();
    private readonly Database db = new(":memory:");

    public void Dispose()
    {
        http.Dispose();
        db.Dispose();
    }

    private static StartRequest Request(string id = "CB1001N1", long cents = 125050) => new(
        id,
        "order-token",
        cents,
        new Address("Rahim Uddin", "01712345678", "House 4, Road 2", "Dhanmondi", "Dhaka"),
        "shopper@example.com",
        "203.0.113.7",
        "https://shop.example/api/payments/order-token/return",
        "https://shop.example/api/payments/order-token/cancel");

    private BkashProvider Bkash(FakeBkash fake) => new(FakeBkash.Keys, fake.Address, http, db, clock);

    // bKash

    [Fact]
    public async Task starts_a_bkash_payment_with_the_amount_the_invoice_and_the_way_back()
    {
        await using var fake = await FakeBkash.Start();
        var started = await Bkash(fake).Start(Request());
        var payment = Assert.Single(fake.Payments.Values);
        Assert.Equal(new Started(payment.Id, $"https://sandbox.payment.bkash.com/?paymentId={payment.Id}&hash=abc&mode=0011&apiVersion=v2/"), started);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["payerReference"] = "01712345678",
                ["callbackURL"] = "https://shop.example/api/payments/order-token/return",
                ["amount"] = "1250.50",
                ["currency"] = "BDT",
                ["intent"] = "sale",
                ["merchantInvoiceNumber"] = "CB1001N1",
            },
            payment.Created);
    }

    [Fact]
    public async Task signs_in_to_bkash_once_and_keeps_the_token_across_a_restart()
    {
        await using var fake = await FakeBkash.Start();
        await Bkash(fake).Start(Request("CB1001N1"));
        await Bkash(fake).Start(Request("CB1002N1"));
        // A new provider, as after a restart, reads the token from provider_tokens.
        await Bkash(fake).Start(Request("CB1003N1"));
        Assert.Equal((1, 0), (fake.Grants, fake.Refreshes));
        Assert.Equal(3, fake.Payments.Count);
    }

    [Fact]
    public async Task renews_the_bkash_token_before_it_ends_and_signs_in_again_when_renewing_is_refused()
    {
        await using var fake = await FakeBkash.Start();
        var bkash = Bkash(fake);
        await bkash.Start(Request("CB1001N1"));
        clock.Pass(TimeSpan.FromMinutes(54));
        await bkash.Start(Request("CB1002N1"));
        Assert.Equal((1, 0), (fake.Grants, fake.Refreshes));
        clock.Pass(TimeSpan.FromMinutes(2));
        await bkash.Start(Request("CB1003N1"));
        Assert.Equal((1, 1), (fake.Grants, fake.Refreshes));
        fake.RefuseRefresh = true;
        clock.Pass(TimeSpan.FromMinutes(56));
        await bkash.Start(Request("CB1004N1"));
        Assert.Equal((2, 1), (fake.Grants, fake.Refreshes));
    }

    [Fact]
    public async Task signs_in_to_bkash_again_after_it_refuses_the_token()
    {
        await using var fake = await FakeBkash.Start();
        var bkash = Bkash(fake);
        await bkash.Start(Request("CB1001N1"));
        fake.ForgetTokens();
        var refused = await Assert.ThrowsAsync<ProviderException>(() => bkash.Start(Request("CB1002N1")));
        Assert.Equal("bKash refused the shop's token at create.", refused.Message);
        await bkash.Start(Request("CB1002N1"));
        Assert.Equal(2, fake.Grants);
    }

    [Fact]
    public async Task takes_bkash_money_only_when_the_shopper_came_back_with_success()
    {
        await using var fake = await FakeBkash.Start();
        var bkash = Bkash(fake);
        var started = await bkash.Start(Request());
        fake.Authorise(started.Reference);
        Assert.Equal(PaymentResult.Pending, await bkash.Confirm(started.Reference, ReturnHint.None));
        Assert.Equal(0, fake.Payments[started.Reference].Executes);
        Assert.Equal(PaymentResult.Paid($"TRX{started.Reference[^4..]}", 125050), await bkash.Confirm(started.Reference, ReturnHint.Success));
        Assert.Equal(1, fake.Payments[started.Reference].Executes);
        // Coming back again only asks.
        Assert.Equal(PaymentResult.Paid($"TRX{started.Reference[^4..]}", 125050), await bkash.Confirm(started.Reference, ReturnHint.Success));
        Assert.Equal(1, fake.Payments[started.Reference].Executes);
    }

    [Fact]
    public async Task takes_nothing_when_the_shopper_left_the_bkash_page()
    {
        await using var fake = await FakeBkash.Start();
        var bkash = Bkash(fake);
        var started = await bkash.Start(Request());
        Assert.Equal(PaymentResult.Failed, await bkash.Confirm(started.Reference, ReturnHint.Failed));
        Assert.Equal(0, fake.Payments[started.Reference].Executes);
    }

    [Fact]
    public async Task asks_bkash_instead_of_executing_again_when_the_answer_is_lost()
    {
        await using var fake = await FakeBkash.Start();
        var bkash = Bkash(fake);
        var started = await bkash.Start(Request());
        fake.Authorise(started.Reference);
        fake.LoseNextExecute = true;
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => bkash.Confirm(started.Reference, ReturnHint.Success));
        Assert.Equal(PaymentResult.Paid($"TRX{started.Reference[^4..]}", 125050), await bkash.Confirm(started.Reference, ReturnHint.Success));
        Assert.Equal(1, fake.Payments[started.Reference].Executes);
    }

    [Fact]
    public async Task executes_a_bkash_payment_at_most_once_even_when_bkash_refused_it()
    {
        await using var fake = await FakeBkash.Start();
        var bkash = Bkash(fake);
        var started = await bkash.Start(Request());
        // A forged success before the shopper paid: bKash refuses, and the shop never executes this payment again.
        Assert.Equal(PaymentResult.Failed, await bkash.Confirm(started.Reference, ReturnHint.Success));
        fake.Authorise(started.Reference);
        Assert.Equal(PaymentResult.Pending, await bkash.Confirm(started.Reference, ReturnHint.Success));
        Assert.Equal(1, fake.Payments[started.Reference].Executes);
    }

    [Fact]
    public async Task refunds_a_bkash_payment()
    {
        await using var fake = await FakeBkash.Start();
        var bkash = Bkash(fake);
        var started = await bkash.Start(Request());
        fake.Authorise(started.Reference);
        var paid = await bkash.Confirm(started.Reference, ReturnHint.Success);
        var wrong = await Assert.ThrowsAsync<ProviderException>(() => bkash.Refund(new RefundRequest(started.Reference, "TRX-WRONG", 125050)));
        Assert.Equal("bKash refund answered 2077 Invalid TrxID.", wrong.Message);
        Assert.Equal(RefundOutcome.Done, await bkash.Refund(new RefundRequest(started.Reference, paid.TransactionId, 125050)));
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["paymentId"] = started.Reference,
                ["trxId"] = paid.TransactionId!,
                ["refundAmount"] = "1250.50",
                ["sku"] = "order",
                ["reason"] = "Refund",
            },
            Assert.Single(fake.Refunds));
        // bKash refuses more than is left to refund, so the money cannot go back twice.
        var again = await Assert.ThrowsAsync<ProviderException>(() => bkash.Refund(new RefundRequest(started.Reference, paid.TransactionId, 125050)));
        Assert.Equal("bKash refund answered 2072 Refund amount not valid.", again.Message);
        Assert.Single(fake.Refunds);
    }

    [Fact]
    public async Task says_what_bkash_refused_without_its_keys()
    {
        await using var fake = await FakeBkash.Start();
        var wrong = new BkashProvider(FakeBkash.Keys with { AppSecret = "not-the-secret" }, fake.Address, http, db, clock);
        var refused = await Assert.ThrowsAsync<ProviderException>(() => wrong.Start(Request()));
        Assert.Equal("bKash refused the shop's sign-in: 9999 Invalid or unrecognized access credentials.", refused.Message);
        Assert.DoesNotContain("not-the-secret", refused.Message);
    }

    [Fact]
    public void writes_and_reads_amounts_as_the_providers_do()
    {
        Assert.Equal(("1250.50", "70.00", "0.05"), (Answers.Amount(125050), Answers.Amount(7000), Answers.Amount(5)));
        Assert.Equal((125050, 125000, 125050, 7000), (Answers.Cents("1250.50"), Answers.Cents("1250"), Answers.Cents("1250.5"), Answers.Cents("70.00")));
        Assert.Throws<ProviderException>(() => Answers.Cents("12.345"));
        Assert.Throws<ProviderException>(() => Answers.Cents("-5"));
        Assert.Throws<ProviderException>(() => Answers.Cents("five"));
    }

    // Nagad

    [Fact]
    public async Task starts_a_nagad_payment_with_details_encrypted_for_nagad_and_signed_by_the_shop()
    {
        await using var fake = await FakeNagad.Start();
        var started = await new NagadProvider(fake.Keys, fake.Address, http, clock).Start(Request());
        var payment = Assert.Single(fake.Payments.Values);
        Assert.Equal(new Started("REFCB1001N1", "https://sandbox-ssl.mynagad.com/check-out/REFCB1001N1"), started);
        Assert.Equal(("CB1001N1", "1250.50", "https://shop.example/api/payments/order-token/return"), (payment.OrderId, payment.Amount, payment.CallbackUrl));
        // Bangladesh time, six hours ahead of the clock's 06:00 UTC.
        Assert.Equal("20260301120000", payment.DateTime);
        Assert.All(fake.Headers, headers => Assert.Equal(("v-0.2.0", "PC_WEB", "203.0.113.7"), (headers["X-KM-Api-Version"], headers["X-KM-Client-Type"], headers["X-KM-IP-V4"])));
        Assert.Equal(2, fake.Headers.Count);
    }

    [Fact]
    public async Task says_a_nagad_payment_is_paid_only_when_nagad_says_success()
    {
        await using var fake = await FakeNagad.Start();
        var nagad = new NagadProvider(fake.Keys, fake.Address, http, clock);
        var started = await nagad.Start(Request());
        Assert.Equal(PaymentResult.Pending, await nagad.Confirm(started.Reference, ReturnHint.Success));
        fake.Payments[started.Reference].Status = "Success";
        Assert.Equal(PaymentResult.Paid("NGCB1001N1", 125050), await nagad.Confirm(started.Reference, ReturnHint.None));
        var other = await nagad.Start(Request("CB1002N1"));
        fake.Payments[other.Reference].Status = "Aborted";
        Assert.Equal(PaymentResult.Failed, await nagad.Confirm(other.Reference, ReturnHint.None));
    }

    [Fact]
    public async Task refuses_a_nagad_answer_that_nagad_did_not_sign()
    {
        await using var fake = await FakeNagad.Start();
        fake.SignWithWrongKey = true;
        var refused = await Assert.ThrowsAsync<ProviderException>(() => new NagadProvider(fake.Keys, fake.Address, http, clock).Start(Request()));
        Assert.Equal("Nagad initialize answer was not signed with Nagad's key.", refused.Message);
        Assert.DoesNotContain(fake.Payments.Values, payment => payment.CallbackUrl is not null);
    }

    [Fact]
    public async Task leaves_nagad_refunds_to_staff()
    {
        await using var fake = await FakeNagad.Start();
        var outcome = await new NagadProvider(fake.Keys, fake.Address, http, clock).Refund(new RefundRequest("REFCB1001N1", "NGCB1001N1", 125050));
        Assert.Equal(RefundOutcome.Manual, outcome);
        Assert.Empty(fake.Headers);
    }

    [Fact]
    public async Task reads_nagad_keys_as_pem_or_base64_and_refuses_a_public_key_for_the_private_one()
    {
        await using var fake = await FakeNagad.Start();
        var pem = fake.Keys with
        {
            NagadPublicKey = fake.NagadPublicPem.Replace("\n", "\\n", StringComparison.Ordinal),
            PrivateKey = fake.ShopPrivatePem,
        };
        Assert.Equal("REFCB1001N1", (await new NagadProvider(pem, fake.Address, http, clock).Start(Request())).Reference);
        var swapped = fake.Keys with { PrivateKey = fake.Keys.NagadPublicKey };
        var refused = Assert.Throws<InvalidOperationException>(() => new NagadProvider(swapped, fake.Address, http, clock));
        Assert.Equal("NAGAD_PRIVATE_KEY in .env could not be read as a private RSA key. Put in the PEM text, or its base64 body on one line.", refused.Message);
        Assert.Throws<InvalidOperationException>(() => new NagadProvider(fake.Keys with { NagadPublicKey = "not a key" }, fake.Address, http, clock));
    }

    // Connecting

    [Fact]
    public void offers_the_pretend_provider_only_in_development_and_only_without_keys()
    {
        var bkashKeys = new Settings
        {
            BkashAppKey = "app-key",
            BkashAppSecret = "app-secret",
            BkashUsername = "shop-user",
            BkashPassword = "shop-pass",
        };
        var development = Providers.Connect(new Settings { Development = true }, http, db, clock);
        Assert.IsType<TestProvider>(development[PaymentMethod.Bkash]);
        Assert.Same(development[PaymentMethod.Bkash], development[PaymentMethod.Nagad]);
        Assert.Empty(Providers.Connect(new Settings(), http, db, clock));
        var production = Providers.Connect(bkashKeys, http, db, clock);
        Assert.Equal(new[] { PaymentMethod.Bkash }, production.Keys);
        Assert.IsType<BkashProvider>(production[PaymentMethod.Bkash]);
        var mixed = Providers.Connect(bkashKeys with { Development = true }, http, db, clock);
        Assert.IsType<BkashProvider>(mixed[PaymentMethod.Bkash]);
        Assert.IsType<TestProvider>(mixed[PaymentMethod.Nagad]);
    }

    [Fact]
    public void refuses_to_start_with_only_some_keys_of_a_provider()
    {
        var refused = Assert.Throws<InvalidOperationException>(() =>
            Providers.Connect(new Settings { BkashAppKey = "app-key-123", BkashPassword = "pass-456" }, http, db, clock));
        Assert.Equal(
            "bKash needs BKASH_APP_KEY, BKASH_APP_SECRET, BKASH_USERNAME, BKASH_PASSWORD in .env together. Missing: BKASH_APP_SECRET, BKASH_USERNAME.",
            refused.Message);
        Assert.Throws<InvalidOperationException>(() => Providers.Connect(new Settings { NagadMerchantId = "683002007104225" }, http, db, clock));
    }

    [Fact]
    public void says_at_the_start_how_each_way_to_pay_works_without_naming_keys()
    {
        var connected = new Dictionary<PaymentMethod, IPaymentProvider> { [PaymentMethod.Bkash] = new StandIn(), [PaymentMethod.Nagad] = new TestProvider() };
        Assert.Equal(
            new[] { "bKash uses its sandbox, so no real money moves. PAYMENTS_LIVE=true takes real money.", "Nagad opens the pretend payment page, as .env has no keys for it. No money moves." },
            Providers.Describe(connected, new Settings()));
        Assert.Equal(new[] { "bKash is not offered, as .env has no keys for it.", "Nagad is not offered, as .env has no keys for it." }, Providers.Describe(new Dictionary<PaymentMethod, IPaymentProvider>(), new Settings { PaymentsLive = true }));
    }

    // The whole way, through the shop's own addresses

    [Fact]
    public async Task pays_with_bkash_from_the_order_to_the_order_page()
    {
        await using var bkash = await FakeBkash.Start();
        await using var server = await TestServer.Start(settings => settings with
        {
            BkashAppKey = FakeBkash.Keys.AppKey,
            BkashAppSecret = FakeBkash.Keys.AppSecret,
            BkashUsername = FakeBkash.Keys.Username,
            BkashPassword = FakeBkash.Keys.Password,
            BkashUrl = bkash.Address.ToString(),
        });
        using var browser = server.Browser();
        var methods = await (await browser.Get("/api/payment-methods")).Read();
        Assert.Equal(new[] { "bkash", "cash_on_delivery" }, methods.EnumerateArray().Select(m => m.GetProperty("method").GetString()));

        var placed = await browser.PlaceOrder(await browser.VariantInStock(), await browser.SolveCaptcha("checkout"), method: "bkash");
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var order = await placed.Read();
        var token = order.GetProperty("token").GetString()!;
        Assert.Equal("awaiting_payment", order.GetProperty("status").GetString());

        // The shopper closes bKash's page: nothing is taken, and the order waits.
        var first = await (await browser.Post($"/api/orders/{token}/pay", new { method = "bkash" })).Read();
        var cancelledPayment = Assert.Single(bkash.Payments.Values);
        Assert.Equal($"https://sandbox.payment.bkash.com/?paymentId={cancelledPayment.Id}&hash=abc&mode=0011&apiVersion=v2/", first.GetProperty("redirectUrl").GetString());
        Assert.Equal($"{server.Origin}/api/payments/{token}/return", cancelledPayment.Created["callbackURL"]);
        var back = await browser.Get($"/api/payments/{token}/return?paymentID={cancelledPayment.Id}&status=cancel&signature=abc");
        Assert.Equal((HttpStatusCode.Redirect, $"/order/{token}?from=payment"), (back.StatusCode, back.Headers.Location?.OriginalString));
        Assert.Equal("awaiting_payment", (await (await browser.Get($"/api/orders/{token}")).Read()).GetProperty("status").GetString());

        // The shopper tries again and pays.
        await browser.Post($"/api/orders/{token}/pay", new { method = "bkash" });
        var payment = bkash.Payments.Values.Single(p => p.Id != cancelledPayment.Id);
        Assert.Equal(Answers.Amount(order.GetProperty("totalCents").GetInt64()), payment.Created["amount"]);
        bkash.Authorise(payment.Id);
        back = await browser.Get($"/api/payments/{token}/return?paymentID={payment.Id}&status=success&signature=abc");
        Assert.Equal((HttpStatusCode.Redirect, $"/order/{token}?from=payment"), (back.StatusCode, back.Headers.Location?.OriginalString));
        var paid = await (await browser.Get($"/api/orders/{token}")).Read();
        Assert.Equal(
            ("placed", "paid", $"TRX{payment.Id[^4..]}"),
            (paid.GetProperty("status").GetString(), paid.GetProperty("paymentStatus").GetString(), paid.GetProperty("transactionId").GetString()));

        // A reload of the return address asks bKash again and takes nothing more.
        await browser.Get($"/api/payments/{token}/return?paymentID={payment.Id}&status=success");
        Assert.Equal((0, 1), (cancelledPayment.Executes, payment.Executes));
    }
}

/// <summary>A small web server on a free port, playing a payment provider.</summary>
public sealed class StandInSite : IAsyncDisposable
{
    private readonly WebApplication app;

    private StandInSite(WebApplication app, Uri address)
    {
        this.app = app;
        Address = address;
    }

    public Uri Address { get; }

    public static async Task<StandInSite> Start(Action<WebApplication> map)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        map(app);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new StandInSite(app, new Uri(address.TrimEnd('/') + "/"));
    }

    public static async Task<Dictionary<string, string>> Body(HttpContext context) =>
        await context.Request.ReadFromJsonAsync<Dictionary<string, string>>() ?? [];

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

/// <summary>Plays bKash Tokenized Checkout v2 as its documents show it: sign-in, renewal, create, execute, query and refund.</summary>
public sealed class FakeBkash : IAsyncDisposable
{
    public static readonly BkashKeys Keys = new("app-key", "app-secret", "shop-user", "shop-pass");

    private readonly object gate = new();
    private StandInSite? site;
    private int issued;
    private string idToken = "";
    private string refreshToken = "";

    public sealed class Payment
    {
        public required string Id { get; init; }
        public required Dictionary<string, string> Created { get; init; }
        public string Status { get; set; } = "Initiated";
        public bool Authorised { get; set; }
        public string? Transaction { get; set; }
        public int Executes { get; set; }
        public long RefundedCents { get; set; }
    }

    public int Grants { get; private set; }
    public int Refreshes { get; private set; }
    public bool RefuseRefresh { get; set; }

    /// <summary>The next execute takes the money, and then the connection drops before the answer.</summary>
    public bool LoseNextExecute { get; set; }

    public Dictionary<string, Payment> Payments { get; } = [];
    public List<Dictionary<string, string>> Refunds { get; } = [];
    public Uri Address => new(site!.Address, "v2/");

    public static async Task<FakeBkash> Start()
    {
        var fake = new FakeBkash();
        fake.site = await StandInSite.Start(fake.Map);
        return fake;
    }

    /// <summary>The shopper types their wallet number, code and PIN on bKash's page.</summary>
    public void Authorise(string paymentId)
    {
        lock (gate) Payments[paymentId].Authorised = true;
    }

    /// <summary>bKash stops taking the tokens it gave out, as when they end early.</summary>
    public void ForgetTokens()
    {
        lock (gate) idToken = "forgotten";
    }

    public ValueTask DisposeAsync() => site!.DisposeAsync();

    private void Map(WebApplication app)
    {
        const string root = "/v2/tokenized-checkout/";
        app.MapPost(root + "auth/grant-token", async (HttpContext context) =>
        {
            var body = await StandInSite.Body(context);
            lock (gate)
            {
                if (context.Request.Headers["username"] != Keys.Username || context.Request.Headers["password"] != Keys.Password
                    || body.GetValueOrDefault("app_key") != Keys.AppKey || body.GetValueOrDefault("app_secret") != Keys.AppSecret)
                    return Results.Json(new Dictionary<string, string> { ["statusCode"] = "9999", ["statusMessage"] = "Invalid or unrecognized access credentials" });
                Grants++;
                return Results.Json(NewToken());
            }
        });
        app.MapPost(root + "auth/refresh-token", async (HttpContext context) =>
        {
            var body = await StandInSite.Body(context);
            lock (gate)
            {
                if (RefuseRefresh || body.GetValueOrDefault("refresh_token") != refreshToken || body.GetValueOrDefault("app_secret") != Keys.AppSecret)
                    return Results.Json(new Dictionary<string, string> { ["statusCode"] = "9999", ["statusMessage"] = "System error" });
                Refreshes++;
                return Results.Json(NewToken());
            }
        });
        app.MapPost(root + "payment/create", async (HttpContext context) =>
        {
            var body = await StandInSite.Body(context);
            lock (gate)
            {
                if (!SignedIn(context)) return Results.StatusCode(StatusCodes.Status401Unauthorized);
                var id = $"TR0011{Payments.Count + 1:D4}";
                Payments[id] = new Payment { Id = id, Created = body };
                var back = body["callbackURL"];
                return Results.Json(new Dictionary<string, string>
                {
                    ["paymentId"] = id,
                    ["bkashURL"] = $"https://sandbox.payment.bkash.com/?paymentId={id}&hash=abc&mode=0011&apiVersion=v2/",
                    ["callbackURL"] = back,
                    ["successCallbackURL"] = $"{back}?paymentID={id}&status=success&signature=sig",
                    ["failureCallbackURL"] = $"{back}?paymentID={id}&status=failure&signature=sig",
                    ["cancelledCallbackURL"] = $"{back}?paymentID={id}&status=cancel&signature=sig",
                    ["amount"] = body["amount"],
                    ["intent"] = "sale",
                    ["currency"] = "BDT",
                    ["paymentCreateTime"] = "2026-03-01T12:00:00:000 GMT+0600",
                    ["transactionStatus"] = "Initiated",
                    ["merchantInvoiceNumber"] = body["merchantInvoiceNumber"],
                    ["signature"] = "sig",
                });
            }
        });
        app.MapPost(root + "payment/execute", async (HttpContext context) =>
        {
            var body = await StandInSite.Body(context);
            lock (gate)
            {
                if (!SignedIn(context)) return Results.StatusCode(StatusCodes.Status401Unauthorized);
                var payment = Payments[body["paymentId"]];
                payment.Executes++;
                if (payment.Status == "Completed") return Refused("payment_already_completed", "2062", "The payment has already been completed");
                if (!payment.Authorised) return Refused("invalid_payment_state", "2056", "Invalid Payment State");
                payment.Status = "Completed";
                payment.Transaction = $"TRX{payment.Id[^4..]}";
                if (LoseNextExecute)
                {
                    LoseNextExecute = false;
                    context.Abort();
                    return Results.Empty;
                }
                return Results.Json(State(payment));
            }
        });
        app.MapPost(root + "query/payment", async (HttpContext context) =>
        {
            var body = await StandInSite.Body(context);
            lock (gate)
            {
                if (!SignedIn(context)) return Results.StatusCode(StatusCodes.Status401Unauthorized);
                return Payments.TryGetValue(body["paymentId"], out var payment)
                    ? Results.Json(State(payment))
                    : Refused("invalid_payment_id", "2002", "Invalid Payment ID");
            }
        });
        app.MapPost(root + "refund/payment/transaction", async (HttpContext context) =>
        {
            var body = await StandInSite.Body(context);
            lock (gate)
            {
                if (!SignedIn(context)) return Results.StatusCode(StatusCodes.Status401Unauthorized);
                var payment = Payments[body["paymentId"]];
                if (payment.Transaction != body["trxId"]) return Refused("invalid_trx_id", "2077", "Invalid TrxID");
                var cents = Answers.Cents(body["refundAmount"]);
                if (payment.RefundedCents + cents > Answers.Cents(payment.Created["amount"]))
                    return Refused("refund_amount_exceed_payment_amount", "2072", "Refund amount not valid");
                payment.RefundedCents += cents;
                Refunds.Add(body);
                return Results.Json(new Dictionary<string, string>
                {
                    ["originalTrxId"] = payment.Transaction,
                    ["refundTrxId"] = $"RF{payment.Transaction}",
                    ["refundTransactionStatus"] = "Completed",
                    ["originalTrxAmount"] = payment.Created["amount"],
                    ["refundAmount"] = body["refundAmount"],
                    ["currency"] = "BDT",
                    ["completedTime"] = "2026-03-01T12:30:00:000 GMT+0600",
                    ["sku"] = body["sku"],
                    ["reason"] = body["reason"],
                });
            }
        });
    }

    private bool SignedIn(HttpContext context) =>
        context.Request.Headers.Authorization == idToken && context.Request.Headers["X-App-Key"] == Keys.AppKey;

    private Dictionary<string, object> NewToken()
    {
        issued++;
        idToken = $"id-token-{issued}";
        refreshToken = $"refresh-token-{issued}";
        return new()
        {
            ["statusCode"] = "0000",
            ["statusMessage"] = "Successful",
            ["id_token"] = idToken,
            ["token_type"] = "Bearer",
            ["expires_in"] = 3600,
            ["refresh_token"] = refreshToken,
        };
    }

    /// <summary>A refusal as bKash's documents show it. They do not say which HTTP status comes with one.</summary>
    private static IResult Refused(string internalCode, string code, string message) => Results.Json(
        new Dictionary<string, string?> { ["internalCode"] = internalCode, ["externalCode"] = code, ["errorMessageEn"] = message, ["errorMessageBn"] = null },
        statusCode: StatusCodes.Status400BadRequest);

    private static Dictionary<string, string> State(Payment payment)
    {
        var state = new Dictionary<string, string>
        {
            ["paymentId"] = payment.Id,
            ["verificationStatus"] = payment.Authorised ? "Complete" : "Incomplete",
            ["amount"] = payment.Created["amount"],
            ["currency"] = "BDT",
            ["intent"] = "sale",
            ["merchantInvoice"] = payment.Created["merchantInvoiceNumber"],
            ["transactionStatus"] = payment.Status,
        };
        if (payment.Transaction is not null)
        {
            state["trxId"] = payment.Transaction;
            state["maxRefundableAmount"] = Answers.Amount(Answers.Cents(payment.Created["amount"]) - payment.RefundedCents);
        }
        return state;
    }
}

/// <summary>
/// Plays Nagad's online payment: initialize and complete, each encrypted and signed both ways, and verify.
/// It has its own key pair and knows the shop's public key, as the real Nagad would.
/// </summary>
public sealed class FakeNagad : IAsyncDisposable
{
    public const string MerchantId = "683002007104225";

    private readonly object gate = new();
    private readonly RSA nagad = RSA.Create(2048);
    private readonly RSA shop = RSA.Create(2048);
    private readonly RSA stranger = RSA.Create(2048);
    private StandInSite? site;

    public sealed class Payment
    {
        public required string Reference { get; init; }
        public required string OrderId { get; init; }
        public required string Challenge { get; init; }
        public required string DateTime { get; init; }
        public string? Amount { get; set; }
        public string? CallbackUrl { get; set; }
        public string Status { get; set; } = "Initiated";
    }

    public bool SignWithWrongKey { get; set; }
    public Dictionary<string, Payment> Payments { get; } = [];

    /// <summary>The X-KM headers of each initialize and complete.</summary>
    public List<Dictionary<string, string>> Headers { get; } = [];

    public Uri Address => new(site!.Address, "api/dfs/");

    /// <summary>As the shop puts them in .env: base64 bodies on one line.</summary>
    public NagadKeys Keys => new(MerchantId, Convert.ToBase64String(nagad.ExportSubjectPublicKeyInfo()), Convert.ToBase64String(shop.ExportPkcs8PrivateKey()));

    public string NagadPublicPem => nagad.ExportSubjectPublicKeyInfoPem();
    public string ShopPrivatePem => shop.ExportPkcs8PrivateKeyPem();

    public static async Task<FakeNagad> Start()
    {
        var fake = new FakeNagad();
        fake.site = await StandInSite.Start(fake.Map);
        return fake;
    }

    public async ValueTask DisposeAsync()
    {
        await site!.DisposeAsync();
        nagad.Dispose();
        shop.Dispose();
        stranger.Dispose();
    }

    private void Map(WebApplication app)
    {
        app.MapPost("/api/dfs/check-out/initialize/{merchant}/{orderId}", async (string merchant, string orderId, HttpContext context) =>
        {
            var body = await StandInSite.Body(context);
            lock (gate)
            {
                Seen(context);
                var hidden = Open(body);
                if (hidden is null || merchant != MerchantId || hidden["merchantId"] != MerchantId || hidden["orderId"] != orderId
                    || hidden["datetime"] != body["dateTime"] || hidden["challenge"].Length < 20 || context.Request.Query["locale"] != "EN")
                    return Results.Json(new { reason = "Invalid", message = "Invalid request" }, statusCode: 400);
                var reference = $"REF{orderId}";
                var challenge = $"nagad-challenge-{orderId}";
                Payments[reference] = new Payment { Reference = reference, OrderId = orderId, Challenge = challenge, DateTime = body["dateTime"] };
                return Results.Json(Seal(new Dictionary<string, string>
                {
                    ["paymentReferenceId"] = reference,
                    ["challenge"] = challenge,
                    ["acceptDateTime"] = body["dateTime"],
                }));
            }
        });
        app.MapPost("/api/dfs/check-out/complete/{reference}", async (string reference, HttpContext context) =>
        {
            var body = await StandInSite.Body(context);
            lock (gate)
            {
                Seen(context);
                var hidden = Open(body);
                if (hidden is null || !Payments.TryGetValue(reference, out var payment) || hidden["challenge"] != payment.Challenge
                    || hidden["merchantId"] != MerchantId || hidden["orderId"] != payment.OrderId || hidden["currencyCode"] != "050")
                    return Results.Json(new { reason = "Invalid", message = "Invalid challenge" }, statusCode: 400);
                payment.Amount = hidden["amount"];
                payment.CallbackUrl = body["merchantCallbackURL"];
                return Results.Json(new Dictionary<string, string>
                {
                    ["status"] = "Success",
                    ["callBackUrl"] = $"https://sandbox-ssl.mynagad.com/check-out/{reference}",
                });
            }
        });
        app.MapGet("/api/dfs/verify/payment/{reference}", (string reference) =>
        {
            lock (gate)
            {
                if (!Payments.TryGetValue(reference, out var payment))
                    return Results.Json(new { reason = "Invalid", message = "Payment not found" }, statusCode: 404);
                return Results.Json(new Dictionary<string, string?>
                {
                    ["merchantId"] = MerchantId,
                    ["orderId"] = payment.OrderId,
                    ["paymentRefId"] = reference,
                    ["amount"] = payment.Amount,
                    ["clientMobileNo"] = "017****5678",
                    ["issuerPaymentRefNo"] = payment.Status == "Success" ? $"NG{payment.OrderId}" : null,
                    ["status"] = payment.Status,
                    ["statusCode"] = "000",
                });
            }
        });
    }

    private void Seen(HttpContext context) => Headers.Add(new Dictionary<string, string>
    {
        ["X-KM-Api-Version"] = context.Request.Headers["X-KM-Api-Version"].ToString(),
        ["X-KM-Client-Type"] = context.Request.Headers["X-KM-Client-Type"].ToString(),
        ["X-KM-IP-V4"] = context.Request.Headers["X-KM-IP-V4"].ToString(),
    });

    /// <summary>What the shop hid, if the shop's key signed it.</summary>
    private Dictionary<string, string>? Open(Dictionary<string, string> body)
    {
        var plain = nagad.Decrypt(Convert.FromBase64String(body["sensitiveData"]), RSAEncryptionPadding.Pkcs1);
        return shop.VerifyData(plain, Convert.FromBase64String(body["signature"]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(plain)
            : null;
    }

    private Dictionary<string, string> Seal(Dictionary<string, string> hidden)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(hidden);
        return new()
        {
            ["sensitiveData"] = Convert.ToBase64String(shop.Encrypt(plain, RSAEncryptionPadding.Pkcs1)),
            ["signature"] = Convert.ToBase64String((SignWithWrongKey ? stranger : nagad).SignData(plain, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)),
        };
    }
}
