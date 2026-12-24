using System.Net;
using System.Text;
using Cubby.Accounts;
using Cubby.Data;
using Cubby.Security;
using Microsoft.AspNetCore.Http;

namespace Cubby.Tests;

/// <summary>Attacks on a running server, one for each defence. Add one here for each new defence.</summary>
public sealed class SecurityTests
{
    [Fact]
    public async Task changes_from_other_sites_are_refused()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser(fromShopPages: false);
        async Task<HttpStatusCode> Quote(params (string Name, string Value)[] headers)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quote")
            {
                Content = new StringContent("""{"items":[]}""", Encoding.UTF8, "application/json"),
            };
            foreach (var (name, value) in headers) request.Headers.Add(name, value);
            return (await browser.Send(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await Quote());
        Assert.Equal(HttpStatusCode.Forbidden, await Quote(("Origin", "https://evil.example")));
        Assert.Equal(HttpStatusCode.Forbidden, await Quote(("Sec-Fetch-Site", "cross-site")));
        Assert.Equal(HttpStatusCode.Forbidden, await Quote(("Sec-Fetch-Site", "same-site")));
        Assert.Equal(HttpStatusCode.Forbidden, await Quote(("Sec-Fetch-Site", "cross-site"), ("Origin", server.Origin)));
        Assert.Equal(HttpStatusCode.OK, await Quote(("Origin", server.Origin)));
        Assert.Equal(HttpStatusCode.OK, await Quote(("Sec-Fetch-Site", "same-origin")));

        // Reading needs no such proof.
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/api/shop")).StatusCode);
    }

    [Fact]
    public async Task bodies_must_be_json()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var body = Encoding.UTF8.GetBytes("""{"items":[]}""");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await browser.PostRaw("/api/quote", body, "text/plain")).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await browser.PostRaw("/api/quote", body, "application/x-www-form-urlencoded")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostRaw("/api/quote", body, "application/json")).StatusCode);
    }

    [Fact]
    public async Task a_busy_address_is_told_to_wait_and_then_shut_out()
    {
        await using var server = await TestServer.Start(limits: new Limits { Requests = 5, RefusalsToShutOut = 3 });
        using var browser = server.Browser();
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await browser.Get("/api/shop")).StatusCode);

        var refused = await browser.Get("/api/shop");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Contains("Too many requests", (await refused.Failure()).Error);

        await browser.Get("/api/shop");
        await browser.Get("/api/shop");
        var shutOut = await browser.Get("/api/shop");
        Assert.Equal(HttpStatusCode.TooManyRequests, shutOut.StatusCode);
        Assert.True(shutOut.Headers.ConnectionClose);
        Assert.Contains(server.Service<SecurityLog>().Latest(), e => e.Kind == "address shut out" && e.Ip == "127.0.0.1");

        server.Clock.Pass(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/api/shop")).StatusCode);
    }

    [Fact]
    public async Task x_forwarded_for_is_believed_only_from_trusted_proxies()
    {
        var limits = new Limits { Requests = 3 };
        await using (var direct = await TestServer.Start(limits: limits))
        {
            using var first = direct.Browser("203.0.113.1");
            using var second = direct.Browser("203.0.113.2");
            for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await first.Get("/api/shop")).StatusCode);
            // Anyone can send the header, so without a trusted proxy both count as the same address.
            Assert.Equal(HttpStatusCode.TooManyRequests, (await second.Get("/api/shop")).StatusCode);
        }

        await using var behindProxy = await TestServer.Start(s => s with { TrustedProxies = [IPNetwork.Parse("127.0.0.1/32")] }, limits);
        using var one = behindProxy.Browser("203.0.113.1");
        using var two = behindProxy.Browser("203.0.113.2");
        using var spoofer = behindProxy.Browser("203.0.113.2, 203.0.113.1");
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await one.Get("/api/shop")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await one.Get("/api/shop")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await two.Get("/api/shop")).StatusCode);
        // The proxy added the last address; the ones before it were written by the sender and are not believed.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await spoofer.Get("/api/shop")).StatusCode);
    }

    [Fact]
    public void the_client_address_comes_only_from_hops_that_trusted_proxies_wrote()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.5");
        context.Request.Headers["X-Forwarded-For"] = "1.2.3.4, 198.51.100.7";
        IPNetwork[] proxies = [IPNetwork.Parse("10.0.0.0/8")];

        Assert.Equal("10.0.0.5", FloodProtection.ClientOf(context, []).ToString());
        Assert.Equal("198.51.100.7", FloodProtection.ClientOf(context, proxies).ToString());
        context.Request.Headers["X-Forwarded-For"] = "1.2.3.4, 198.51.100.7, 10.0.0.9";
        Assert.Equal("198.51.100.7", FloodProtection.ClientOf(context, proxies).ToString());
        context.Request.Headers["X-Forwarded-For"] = "not an address";
        Assert.Equal("10.0.0.5", FloodProtection.ClientOf(context, proxies).ToString());
        context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:10.0.0.5");
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.7:4711";
        Assert.Equal("198.51.100.7", FloodProtection.ClientOf(context, proxies).ToString());

        Assert.Equal("2001:db8:1:2::/64", FloodProtection.KeyOf("2001:db8:1:2:3:4:5:6"));
        Assert.Equal("198.51.100.7", FloodProtection.KeyOf("198.51.100.7"));
    }

    [Fact]
    public async Task a_forged_return_address_cannot_pay_for_an_order()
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
        var order = await (await browser.PlaceOrder(await browser.VariantInStock(), await browser.SolveCaptcha("checkout"), method: "bkash")).Read();
        var token = order.GetProperty("token").GetString()!;
        await browser.Post($"/api/orders/{token}/pay", new { method = "bkash" });
        var payment = Assert.Single(bkash.Payments.Values);

        // Nobody paid on bKash's page, but the return address says success, again and again.
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Redirect, (await browser.Get($"/api/payments/{token}/return?paymentID={payment.Id}&status=success")).StatusCode);
        var after = await (await browser.Get($"/api/orders/{token}")).Read();
        Assert.Equal(("awaiting_payment", "unpaid"), (after.GetProperty("status").GetString(), after.GetProperty("paymentStatus").GetString()));
        // bKash was asked to take the money once, refused, and was not asked again.
        Assert.Equal(("Initiated", 1), (payment.Status, payment.Executes));
    }

    [Fact]
    public async Task paying_has_a_limit_of_its_own()
    {
        await using var server = await TestServer.Start(settings => settings with { Development = true }, new Limits { Payments = 3 });
        using var browser = server.Browser();
        var token = (await (await browser.PlaceOrder(await browser.VariantInStock(), await browser.SolveCaptcha("checkout"), method: "bkash")).Read())
            .GetProperty("token").GetString()!;
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await browser.Post($"/api/orders/{token}/check")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await browser.Post($"/api/orders/{token}/pay", new { method = "bkash" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await browser.Get($"/api/payments/{token}/return?status=success")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.Get($"/api/orders/{token}")).StatusCode);
    }

    [Fact]
    public async Task placing_orders_has_a_limit_of_its_own()
    {
        await using var server = await TestServer.Start(limits: new Limits { Orders = 2 });
        using var browser = server.Browser();
        var variant = await browser.VariantInStock();
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.Created, (await browser.PlaceOrder(variant, await browser.SolveCaptcha("checkout"))).StatusCode);
        var third = await browser.PlaceOrder(variant, await browser.SolveCaptcha("checkout"));
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.InRange(third.Headers.RetryAfter!.Delta!.Value.TotalMinutes, 9, 10);
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/api/shop")).StatusCode);
    }

    [Fact]
    public async Task answers_carry_the_security_headers()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var answer = await browser.Get("/api/shop");
        string Header(string name) => string.Join(", ", answer.Headers.TryGetValues(name, out var values) ? values : []);

        var policy = Header("Content-Security-Policy");
        foreach (var part in new[] { "default-src 'self'", "object-src 'none'", "base-uri 'none'", "frame-ancestors 'none'", "frame-src 'none'" })
            Assert.Contains(part, policy);
        Assert.DoesNotContain("unsafe-inline", policy);
        Assert.DoesNotContain("challenges.cloudflare.com", policy);
        Assert.Equal("nosniff", Header("X-Content-Type-Options"));
        Assert.Equal("DENY", Header("X-Frame-Options"));
        Assert.Equal("same-origin", Header("Referrer-Policy"));
        Assert.True(answer.Headers.CacheControl?.NoStore);
        Assert.Equal("", Header("Server"));
        Assert.Equal("", Header("Strict-Transport-Security"));

        await using var https = await TestServer.Start(s => s with { PublicUrl = "https://shop.example", TurnstileSiteKey = "site", TurnstileSecretKey = "secret" });
        using var secure = https.Browser();
        var secured = await secure.Get("/api/shop");
        Assert.True(secured.Headers.Contains("Strict-Transport-Security"));
        Assert.Contains("frame-src https://challenges.cloudflare.com", string.Join("", secured.Headers.GetValues("Content-Security-Policy")));
        var challenge = await (await secure.Get("/api/captcha?purpose=checkout")).Read();
        Assert.Equal(("turnstile", "site"), (challenge.GetProperty("kind").GetString(), challenge.GetProperty("siteKey").GetString()));
    }

    [Fact]
    public void the_content_policy_allows_only_the_inline_script_and_style_of_the_page()
    {
        var folder = Directory.CreateTempSubdirectory("cubby-page-").FullName;
        try
        {
            const string lamp = "document.documentElement.dataset.lamp = localStorage.getItem('lamp') ?? 'on';";
            const string splash = ".splash { position: fixed; inset: 0; }";
            File.WriteAllText(Path.Combine(folder, "index.html"), $"""
                <!doctype html><html><head>
                <script>{lamp}</script>
                <style>{splash}</style>
                <script type="module" crossorigin src="/assets/index-abc123.js"></script>
                <link rel="stylesheet" href="/assets/index-abc123.css">
                </head><body><div id="root"></div></body></html>
                """);
            var policy = Headers.ContentPolicy(new Settings(), folder);
            string Hash(string text) => $"'sha256-{Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)))}'";

            Assert.Contains($"script-src 'self' {Hash(lamp)};", policy);
            Assert.Contains($"style-src 'self' {Hash(splash)};", policy);
            Assert.DoesNotContain("unsafe", policy);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task secrets_never_leave_the_server()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var response = await browser.Post("/api/account/register", new { name = "Rahim Uddin", email = "rahim@example.com", password = "mango season in rajshahi", captcha = await browser.SolveCaptcha("register") });
        var body = await response.Content.ReadAsStringAsync();
        var cookie = string.Join("; ", response.Headers.GetValues("Set-Cookie"));
        var token = browser.Cookies.GetCookies(server.Address)[ShopApp.SessionCookie]!;

        Assert.DoesNotContain(token.Value, body);
        Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
        Assert.True(token.HttpOnly);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);

        var db = server.Service<Database>();
        Assert.StartsWith("pbkdf2-sha256$1000$", db.One($"SELECT password_hash FROM users WHERE email = {"rahim@example.com"}")!.Text("password_hash"));
        Assert.Equal(AccountService.HashToken(token.Value), db.One($"SELECT token_hash FROM sessions")!.Text("token_hash"));
        Assert.Null(db.One($"SELECT token_hash FROM sessions WHERE token_hash = {token.Value}"));

        await using var https = await TestServer.Start(s => s with { PublicUrl = "https://shop.example" });
        using var secure = https.Browser();
        var signedIn = await secure.SignInAsAdmin();
        Assert.Contains("secure", string.Join("; ", signedIn.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task a_made_up_session_cookie_opens_nothing()
    {
        await using var server = await TestServer.Start();
        foreach (var value in new[] { "made-up", new string('a', 43), new string('b', 500) })
        {
            using var browser = server.Browser();
            browser.Cookies.Add(server.Address, new Cookie(ShopApp.SessionCookie, value));
            Assert.Equal("null", await (await browser.Get("/api/session")).Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, (await browser.Get("/api/admin/dashboard")).StatusCode);
        }
    }

    [Fact]
    public async Task sql_in_a_search_or_an_email_is_only_data()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var search = Uri.EscapeDataString("' OR 1=1; DROP TABLE products; --");
        Assert.Equal(0, (await (await browser.Get($"/api/products?search={search}")).Read()).GetArrayLength());
        Assert.Equal(12, (await (await browser.Get("/api/products")).Read()).GetArrayLength());

        var signIn = await browser.SignIn("admin@example.com' --", "anything at all");
        Assert.Equal(HttpStatusCode.BadRequest, signIn.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SignIn("x@example.com", "' OR '1'='1")).StatusCode);
    }

    [Fact]
    public async Task a_wrong_robot_check_answer_uses_up_its_puzzle()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var variant = await browser.VariantInStock();
        var answer = await browser.SolveCaptcha("checkout");
        var token = answer.Split('~')[0];

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PlaceOrder(variant, $"{token}~0,0,0,0,0,0,0,0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PlaceOrder(variant, answer)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PlaceOrder(variant, "not an answer")).StatusCode);
    }

    [Fact]
    public async Task unknown_addresses_and_odd_purposes_get_plain_refusals()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var missing = await browser.Get("/api/no-such-thing");
        Assert.Equal((HttpStatusCode.NotFound, "There is nothing at this address."), (missing.StatusCode, (await missing.Failure()).Error));
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.Get("/api/captcha?purpose=everything")).StatusCode);
    }
}
