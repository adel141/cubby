using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cubby.Accounts;
using Cubby.Data;
using Cubby.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cubby.Tests;

/// <summary>Accounts, staff, two-step sign-in, payments and the staff area, through HTTP against a running server.</summary>
public sealed class ApiTests
{
    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    [Fact]
    public async Task the_first_start_makes_one_staff_account_that_can_sign_in()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        Assert.Equal("null", await (await browser.Get("/api/session")).Content.ReadAsStringAsync());

        var signedIn = await browser.SignInAsAdmin();
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal("admin", Text(await signedIn.Read(), "role"));
        Assert.Equal(TestServer.AdminEmail, Text(await (await browser.Get("/api/session")).Read(), "email"));
        Assert.Equal(1, (await (await browser.Get("/api/admin/staff")).Read()).GetArrayLength());
    }

    [Fact]
    public async Task without_an_admin_password_the_first_start_prints_a_made_up_one_once()
    {
        using var db = new Database(":memory:");
        var settings = new Settings { AdminEmail = "boss@example.com", PasswordIterations = 1000 };
        var passwords = new Passwords(settings);
        var console = new StringWriter();
        Setup.FirstAdmin(db, passwords, settings, console);

        var password = Regex.Match(console.ToString(), @"Password: (\S+)").Groups[1].Value;
        Assert.Matches(@"^[a-z2-9]{5}(-[a-z2-9]{5}){3}$", password);
        var hash = db.One($"SELECT password_hash FROM users WHERE email = {"boss@example.com"}")!.Text("password_hash");
        Assert.StartsWith("pbkdf2-sha256$1000$", hash);
        Assert.True(await passwords.Matches(password, hash));

        var again = new StringWriter();
        Setup.FirstAdmin(db, passwords, settings, again);
        Assert.Equal("", again.ToString());
    }

    [Fact]
    public void an_admin_password_that_is_short_or_easy_stops_the_first_start()
    {
        using var db = new Database(":memory:");
        foreach (var password in new[] { "short", "password123" })
        {
            var settings = new Settings { AdminPassword = password, PasswordIterations = 1000 };
            Assert.Throws<InvalidOperationException>(() => Setup.FirstAdmin(db, new Passwords(settings), settings, TextWriter.Null));
        }
    }

    [Fact]
    public async Task registering_needs_the_robot_check_then_signs_in()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var details = new { name = "Rahim Uddin", email = "rahim@example.com", password = "mango season in rajshahi" };

        var refused = await browser.Post("/api/account/register", details);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal((Captcha.Failed, "captcha"), await refused.Failure());

        var easy = await browser.Post("/api/account/register", new { details.name, details.email, password = "1234567890", captcha = "none~yet" });
        Assert.Equal(HttpStatusCode.BadRequest, easy.StatusCode);
        Assert.Contains("too easy", (await easy.Failure()).Error);

        var user = await browser.Register(details.email);
        Assert.Equal("customer", Text(user, "role"));
        Assert.Equal(new[] { "email", "id", "name", "role" }, user.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(details.email, Text(await (await browser.Get("/api/session")).Read(), "email"));
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/api/my/orders")).StatusCode);

        var twice = await browser.Post("/api/account/register", new { details.name, details.email, details.password, captcha = await browser.SolveCaptcha("register") });
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
    }

    [Fact]
    public async Task a_robot_check_answer_works_once_for_its_purpose_for_five_minutes()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var variant = await browser.VariantInStock();
        var details = new { name = "Rahim Uddin", email = "rahim@example.com", password = "mango season in rajshahi" };

        var forRegistering = await browser.SolveCaptcha("register");
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PlaceOrder(variant, forRegistering)).StatusCode);
        // The wrong purpose used it up as well.
        var reused = await browser.Post("/api/account/register", new { details.name, details.email, details.password, captcha = forRegistering });
        Assert.Equal((Captcha.Failed, "captcha"), await reused.Failure());

        var late = await browser.SolveCaptcha("register");
        server.Clock.Pass(TimeSpan.FromMinutes(6));
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.Post("/api/account/register", new { details.name, details.email, details.password, captcha = late })).StatusCode);

        var answer = await browser.SolveCaptcha("checkout");
        Assert.Equal(HttpStatusCode.Created, (await browser.PlaceOrder(variant, answer)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PlaceOrder(variant, answer)).StatusCode);
    }

    [Fact]
    public async Task orders_need_the_robot_check_and_a_doubled_request_gets_the_same_order()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var variant = await browser.VariantInStock();
        var key = Guid.NewGuid().ToString();

        var without = await browser.PlaceOrder(variant, null, key);
        Assert.Equal((Captcha.Failed, "captcha"), await without.Failure());

        var placed = await browser.PlaceOrder(variant, await browser.SolveCaptcha("checkout"), key);
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var order = await placed.Read();
        Assert.False(order.TryGetProperty("requestKey", out _));
        Assert.False(order.TryGetProperty("userId", out _));

        var again = await browser.PlaceOrder(variant, null, key);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(Text(order, "number"), Text(await again.Read(), "number"));
    }

    [Fact]
    public async Task orders_placed_while_signed_in_are_kept_in_the_account()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        await browser.Register("rahim@example.com");
        var placed = await browser.PlaceOrder(await browser.VariantInStock(), await browser.SolveCaptcha("checkout"));
        var mine = await (await browser.Get("/api/my/orders")).Read();
        Assert.Equal(Text(await placed.Read(), "number"), Text(mine[0], "number"));

        using var guest = server.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.Get("/api/my/orders")).StatusCode);
    }

    [Fact]
    public async Task failed_sign_ins_look_the_same_whether_the_account_exists_or_not()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var unknown = await browser.SignIn("nobody@example.com", "wrong password here");
        var wrong = await browser.SignIn(TestServer.AdminEmail, "wrong password here");

        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(unknown.StatusCode, wrong.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await wrong.Content.ReadAsStringAsync());
        Assert.Equal("That email and password do not match.", (await wrong.Failure()).Error);
    }

    [Fact]
    public async Task three_wrong_passwords_bring_the_robot_check_and_eight_stop_the_address()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        for (var i = 1; i <= 3; i++)
        {
            var wrong = await browser.SignIn(TestServer.AdminEmail, "not the password");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.Equal(i == 3 ? "captcha" : null, (await wrong.Failure()).Need);
        }

        Assert.Equal((Captcha.Failed, "captcha"), await (await browser.SignInAsAdmin()).Failure());
        for (var i = 4; i <= 8; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SignIn(TestServer.AdminEmail, "not the password", captcha: await browser.SolveCaptcha("sign-in"))).StatusCode);

        // Now even the right password waits.
        var stopped = await browser.SignIn(TestServer.AdminEmail, TestServer.AdminPassword, captcha: await browser.SolveCaptcha("sign-in"));
        Assert.Equal(HttpStatusCode.TooManyRequests, stopped.StatusCode);
        Assert.NotNull(stopped.Headers.RetryAfter);

        server.Clock.Pass(TimeSpan.FromMinutes(16));
        Assert.Equal(HttpStatusCode.OK, (await browser.SignInAsAdmin()).StatusCode);
        var events = (await (await browser.Get("/api/admin/security")).Read()).GetProperty("events");
        Assert.Contains(events.EnumerateArray(), e => Text(e, "kind") == "sign-ins stopped" && Text(e, "ip") == "127.0.0.1");
    }

    [Fact]
    public async Task sessions_end_at_sign_out_and_when_their_time_is_up()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        await browser.Register("rahim@example.com");

        Assert.Equal(HttpStatusCode.NoContent, (await browser.Post("/api/account/sign-out")).StatusCode);
        Assert.Equal("null", await (await browser.Get("/api/session")).Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await browser.SignIn("rahim@example.com", "mango season in rajshahi")).StatusCode);
        server.Clock.Pass(TimeSpan.FromDays(29));
        Assert.NotEqual("null", await (await browser.Get("/api/session")).Content.ReadAsStringAsync());
        server.Clock.Pass(TimeSpan.FromDays(2));
        Assert.Equal("null", await (await browser.Get("/api/session")).Content.ReadAsStringAsync());

        // Staff sessions last twelve hours.
        Assert.Equal(HttpStatusCode.OK, (await browser.SignInAsAdmin()).StatusCode);
        server.Clock.Pass(TimeSpan.FromHours(13));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.Get("/api/admin/dashboard")).StatusCode);

        // The upkeep forgets sessions that have run out.
        await ShopApp.Upkeep(server.App.Services);
        Assert.Equal(0, server.Service<Database>().One($"SELECT COUNT(*) AS n FROM sessions")!.Long("n"));
    }

    [Fact]
    public async Task a_new_password_signs_out_every_other_browser()
    {
        await using var server = await TestServer.Start();
        using var phone = server.Browser();
        using var laptop = server.Browser();
        await phone.SignInAsAdmin();
        await laptop.SignInAsAdmin();

        var wrong = await laptop.Post("/api/account/password", new { current = "not the password", next = "a brand new staff password" });
        Assert.Equal((HttpStatusCode.BadRequest, "Your current password is not right."), (wrong.StatusCode, (await wrong.Failure()).Error));

        var changed = await laptop.Post("/api/account/password", new { current = TestServer.AdminPassword, next = "a brand new staff password" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(TestServer.AdminEmail, Text(await (await laptop.Get("/api/session")).Read(), "email"));
        Assert.Equal("null", await (await phone.Get("/api/session")).Content.ReadAsStringAsync());

        using var other = server.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.SignInAsAdmin()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.SignIn(TestServer.AdminEmail, "a brand new staff password")).StatusCode);
    }

    [Fact]
    public async Task the_staff_area_refuses_guests_and_customers_before_reading_anything()
    {
        await using var server = await TestServer.Start();
        var notJson = Encoding.UTF8.GetBytes("{ this is not json");

        using var guest = server.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostRaw("/api/admin/products", notJson, "application/json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.Get("/api/admin/orders")).StatusCode);

        using var customer = server.Browser();
        await customer.Register("rahim@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostRaw("/api/admin/products", notJson, "application/json")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Get("/api/admin/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Post("/api/admin/two-step/start")).StatusCode);

        using var admin = server.Browser();
        await admin.SignInAsAdmin();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostRaw("/api/admin/products", notJson, "application/json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/api/admin/dashboard?days=7")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Get("/api/admin/dashboard?days=8")).StatusCode);
    }

    [Fact]
    public async Task adding_staff_takes_your_own_password_and_always_a_new_account()
    {
        await using var server = await TestServer.Start();
        using var customer = server.Browser();
        await customer.Register("rahim@example.com");
        using var admin = server.Browser();
        await admin.SignInAsAdmin();
        object NewStaff(string email, string current, string password = "kantha quilts and clay pots") =>
            new { name = "Nusrat Jahan", email, password, current };

        var wrongOwn = await admin.Post("/api/admin/staff", NewStaff("nusrat@example.com", "not my password"));
        Assert.Equal((HttpStatusCode.BadRequest, "Your own password is not right."), (wrongOwn.StatusCode, (await wrongOwn.Failure()).Error));

        // A customer is never made staff: anyone can register with an email that is not theirs.
        var customerEmail = await admin.Post("/api/admin/staff", NewStaff("rahim@example.com", TestServer.AdminPassword));
        Assert.Equal(HttpStatusCode.Conflict, customerEmail.StatusCode);
        Assert.Equal("customer", Text(await (await customer.Get("/api/session")).Read(), "role"));

        var easy = await admin.Post("/api/admin/staff", NewStaff("nusrat@example.com", TestServer.AdminPassword, "qwertyuiop"));
        Assert.Equal(HttpStatusCode.BadRequest, easy.StatusCode);

        var added = await admin.Post("/api/admin/staff", NewStaff("nusrat@example.com", TestServer.AdminPassword));
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var member = await added.Read();
        Assert.Equal(("nusrat@example.com", false), (Text(member, "email"), member.GetProperty("twoStep").GetBoolean()));

        using var nusrat = server.Browser();
        Assert.Equal("admin", Text(await (await nusrat.SignIn("nusrat@example.com", "kantha quilts and clay pots")).Read(), "role"));
        Assert.Equal(2, (await (await admin.Get("/api/admin/staff")).Read()).GetArrayLength());
        var events = (await (await admin.Get("/api/admin/security")).Read()).GetProperty("events");
        Assert.Contains(events.EnumerateArray(), e => Text(e, "kind") == "staff added" && Text(e, "detail") == "nusrat@example.com" && Text(e, "email") == TestServer.AdminEmail);
    }

    [Fact]
    public async Task nobody_can_remove_themselves_so_one_staff_member_always_remains()
    {
        await using var server = await TestServer.Start();
        using var admin = server.Browser();
        var adminId = (await (await admin.SignInAsAdmin()).Read()).GetProperty("id").GetInt64();
        var added = await admin.Post("/api/admin/staff", new { name = "Nusrat Jahan", email = "nusrat@example.com", password = "kantha quilts and clay pots", current = TestServer.AdminPassword });
        var nusratId = (await added.Read()).GetProperty("id").GetInt64();

        var self = await admin.Delete($"/api/admin/staff/{adminId}");
        Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);

        using var nusrat = server.Browser();
        await nusrat.SignIn("nusrat@example.com", "kantha quilts and clay pots");
        Assert.Equal(HttpStatusCode.OK, (await nusrat.Delete($"/api/admin/staff/{adminId}")).StatusCode);
        Assert.Equal("null", await (await admin.Get("/api/session")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await nusrat.Delete($"/api/admin/staff/{nusratId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await nusrat.Delete("/api/admin/staff/999")).StatusCode);
        Assert.Equal(1, (await (await nusrat.Get("/api/admin/staff")).Read()).GetArrayLength());
    }

    [Fact]
    public async Task two_step_sign_in_asks_for_a_code_and_each_code_works_once()
    {
        await using var server = await TestServer.Start();
        using var admin = server.Browser();
        await admin.SignInAsAdmin();

        var offer = await (await admin.Post("/api/admin/two-step/start")).Read();
        var secret = Text(offer, "secret");
        Assert.StartsWith("data:image/svg+xml;base64,", Text(offer, "picture"));
        long Step() => TwoStep.StepAt(server.Clock.Now);
        var nearCodes = new[] { -1, 0, 1 }.Select(near => TwoStep.Code(secret, Step() + near)).ToList();
        var wrongCode = new[] { "000000", "111111", "222222", "333333" }.First(code => !nearCodes.Contains(code));

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/api/admin/two-step/confirm", new { code = wrongCode })).StatusCode);
        var firstCode = TwoStep.Code(secret, Step());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Post("/api/admin/two-step/confirm", new { code = firstCode })).StatusCode);
        Assert.True((await (await admin.Get("/api/admin/security")).Read()).GetProperty("twoStep").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post("/api/admin/two-step/start")).StatusCode);

        using var other = server.Browser();
        var askedForCode = await other.SignInAsAdmin();
        Assert.Equal((HttpStatusCode.Unauthorized, "code"), (askedForCode.StatusCode, (await askedForCode.Failure()).Need));
        // The code that confirmed the setup is used up.
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.SignIn(TestServer.AdminEmail, TestServer.AdminPassword, firstCode)).StatusCode);

        server.Clock.Pass(TimeSpan.FromSeconds(30));
        var nextCode = TwoStep.Code(secret, Step());
        Assert.Equal(HttpStatusCode.OK, (await other.SignIn(TestServer.AdminEmail, TestServer.AdminPassword, nextCode)).StatusCode);
        using var third = server.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await third.SignIn(TestServer.AdminEmail, TestServer.AdminPassword, nextCode)).StatusCode);

        server.Clock.Pass(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Post("/api/admin/two-step/stop", new { code = TwoStep.Code(secret, Step()) })).StatusCode);
        Assert.False((await (await admin.Get("/api/admin/security")).Read()).GetProperty("twoStep").GetBoolean());
        var kinds = (await (await admin.Get("/api/admin/security")).Read()).GetProperty("events").EnumerateArray().Select(e => Text(e, "kind")).ToList();
        Assert.Contains("two-step turned on", kinds);
        Assert.Contains("two-step turned off", kinds);
    }

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    public void two_step_codes_match_rfc_6238(long seconds, string code)
    {
        // The SHA-1 secret of RFC 6238, "12345678901234567890", in base32.
        Assert.Equal(code, TwoStep.Code("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", TwoStep.StepAt(DateTimeOffset.FromUnixTimeSeconds(seconds))));
    }

    [Fact]
    public void a_code_matches_for_now_and_the_step_either_side_but_not_twice()
    {
        var secret = TwoStep.NewSecret();
        var now = new DateTimeOffset(2026, 3, 1, 6, 0, 0, TimeSpan.Zero);
        var step = TwoStep.StepAt(now);
        Assert.Equal(step - 1, TwoStep.Match(secret, TwoStep.Code(secret, step - 1), now, 0));
        Assert.Equal(step + 1, TwoStep.Match(secret, TwoStep.Code(secret, step + 1), now, 0));
        Assert.Null(TwoStep.Match(secret, TwoStep.Code(secret, step - 2), now, 0));
        Assert.Null(TwoStep.Match(secret, TwoStep.Code(secret, step), now, step));
        Assert.Equal(secret, TwoStep.Base32(TwoStep.FromBase32(secret)));
    }

    [Fact]
    public void the_two_step_off_command_turns_it_off_and_writes_it_down()
    {
        using var db = new Database(":memory:");
        db.Run($"INSERT INTO users (email, name, role, password_hash, two_step_secret) VALUES ({"nusrat@example.com"}, {"Nusrat"}, {"admin"}, {"-"}, {"ABCDEFGH"})");
        var log = new SecurityLog(db, TimeProvider.System, NullLogger<SecurityLog>.Instance);

        Assert.True(AccountService.TurnOffTwoStep(db, log, "nusrat@example.com"));
        Assert.Null(db.One($"SELECT two_step_secret FROM users")!.TextOrNull("two_step_secret"));
        Assert.Equal("two-step turned off", log.Latest()[0].Kind);
        Assert.False(AccountService.TurnOffTwoStep(db, log, "nusrat@example.com"));
    }

    [Fact]
    public void qr_codes_grow_with_what_they_hold()
    {
        Assert.Equal(21, QrCode.Encode("A").Size);
        Assert.Equal(57, QrCode.Encode(new string('x', 213)).Size);
        Assert.Equal(61, QrCode.Encode(new string('x', 214)).Size);
        Assert.Equal(177, QrCode.Encode(new string('x', 2331)).Size);
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('x', 2332)));

        // The three finder squares, with their light border.
        var code = QrCode.Encode(TwoStep.AppAddress("Cubby", "admin@example.com", TwoStep.NewSecret()));
        foreach (var (x, y) in new[] { (0, 0), (code.Size - 7, 0), (0, code.Size - 7) })
        {
            Assert.True(code.IsDark(x, y) && code.IsDark(x + 6, y + 6) && code.IsDark(x + 3, y + 3));
            Assert.False(code.IsDark(x + 1, y + 1));
        }
        Assert.StartsWith("data:image/svg+xml;base64,", code.ToSvgDataUrl());
    }

    [Fact]
    public async Task staff_changes_are_written_to_the_security_log()
    {
        await using var server = await TestServer.Start();
        using var shopper = server.Browser();
        var order = await (await shopper.PlaceOrder(await shopper.VariantInStock(), await shopper.SolveCaptcha("checkout"))).Read();

        using var admin = server.Browser();
        await admin.SignInAsAdmin();
        var settings = new
        {
            name = "Cubby",
            open = false,
            notice = "Back on Sunday.",
            phone = "",
            email = "",
            insideDhakaCents = 7000,
            outsideDhakaCents = 13000,
            freeFromCents = 500000,
            maxQtyPerLine = 10,
            lowStockFrom = 5,
            paymentMethods = new[] { "cash_on_delivery" },
        };
        Assert.Equal(HttpStatusCode.OK, (await admin.Put("/api/admin/settings", settings)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Put("/api/admin/coupons", new { code = "tea20", percentOff = 20, minSubtotalCents = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Delete("/api/admin/coupons/TEA20")).StatusCode);
        var moved = await admin.Post($"/api/admin/orders/{order.GetProperty("id").GetInt64()}/status", new { status = "packed" });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        var security = await (await admin.Get("/api/admin/security")).Read();
        Assert.Equal("box", Text(security, "captcha"));
        var events = security.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(
            new[] { "order moved", "coupon deleted", "coupon saved", "shop settings saved", "admin signed in" },
            events.Take(5).Select(e => Text(e, "kind")));
        Assert.Equal($"{Text(order, "number")} to packed", Text(events[0], "detail"));
        Assert.Equal("TEA20, 20% off", Text(events[2], "detail"));
        Assert.Equal("shop closed", Text(events[3], "detail"));
        Assert.All(events.Take(5), e => Assert.Equal((TestServer.AdminEmail, "127.0.0.1"), (Text(e, "email"), Text(e, "ip"))));
        Assert.DoesNotContain(TestServer.AdminPassword, security.GetRawText());
    }

    [Fact]
    public async Task uploads_keep_only_pictures_and_models()
    {
        await using var server = await TestServer.Start();
        using var admin = server.Browser();
        await admin.SignInAsAdmin();

        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
        var saved = await admin.PostRaw("/api/admin/uploads", png, "image/png");
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var path = Text(await saved.Read(), "path");
        Assert.Matches(@"^/uploads/[0-9a-f]{24}\.png$", path);
        var served = await admin.Get(path);
        Assert.Equal("image/png", served.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await served.Content.ReadAsByteArrayAsync());

        byte[] glb = [.. "glTF"u8, 2, 0, 0, 0, 12, 0, 0, 0];
        var model = Text(await (await admin.PostRaw("/api/admin/uploads", glb, "application/octet-stream")).Read(), "path");
        Assert.EndsWith(".glb", model);
        Assert.Equal("model/gltf-binary", (await admin.Get(model)).Content.Headers.ContentType?.MediaType);

        // A page or a script, whatever it claims to be, is refused.
        var html = await admin.PostRaw("/api/admin/uploads", Encoding.UTF8.GetBytes("<script>alert(1)</script>"), "image/png");
        Assert.Equal(HttpStatusCode.BadRequest, html.StatusCode);

        using var customer = server.Browser();
        await customer.Register("rahim@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostRaw("/api/admin/uploads", png, "image/png")).StatusCode);
    }

    // Payments. ProviderTests goes the whole way with a bKash stand-in.

    [Fact]
    public async Task tries_payments_on_the_pretend_page_in_development()
    {
        await using var server = await TestServer.Start(settings => settings with { Development = true });
        using var browser = server.Browser();
        var methods = (await (await browser.Get("/api/payment-methods")).Read()).EnumerateArray().ToList();
        Assert.Equal(new[] { ("bkash", true), ("nagad", true), ("cash_on_delivery", false) }, methods.Select(m => (Text(m, "method"), m.GetProperty("test").GetBoolean())));

        var order = await (await browser.PlaceOrder(await browser.VariantInStock(), await browser.SolveCaptcha("checkout"), method: "nagad")).Read();
        var token = Text(order, "token");
        var pay = await browser.Post($"/api/orders/{token}/pay", new { method = "nagad" });
        Assert.Equal($"/test-payment/{token}", Text(await pay.Read(), "redirectUrl"));
        var declined = await browser.Post($"/api/test-payments/{token}", new { approve = false });
        Assert.Equal("awaiting_payment", Text(await declined.Read(), "status"));

        await browser.Post($"/api/orders/{token}/pay", new { method = "bkash" });
        var paid = await (await browser.Post($"/api/test-payments/{token}", new { approve = true })).Read();
        Assert.Equal(
            ("placed", "paid", "bkash", "TESTCB1001N2"),
            (Text(paid, "status"), Text(paid, "paymentStatus"), Text(paid, "paymentMethod"), Text(paid, "transactionId")));
        Assert.Equal("placed", Text(await (await browser.Post($"/api/orders/{token}/check")).Read(), "status"));
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.Post($"/api/test-payments/{token}", new { approve = "yes" })).StatusCode);
    }

    [Fact]
    public async Task never_offers_pretend_payments_in_production()
    {
        await using var server = await TestServer.Start();
        using var browser = server.Browser();
        var methods = await (await browser.Get("/api/payment-methods")).Read();
        Assert.Equal("cash_on_delivery", Text(Assert.Single(methods.EnumerateArray()), "method"));
        const string unavailable = "That way to pay is not available. Choose another.";
        var refused = await browser.PlaceOrder(await browser.VariantInStock(), await browser.SolveCaptcha("checkout"), method: "bkash");
        Assert.Equal((HttpStatusCode.BadRequest, unavailable), (refused.StatusCode, (await refused.Failure()).Error));

        var token = Text(await (await browser.PlaceOrder(await browser.VariantInStock(), await browser.SolveCaptcha("checkout"))).Read(), "token");
        var pay = await browser.Post($"/api/orders/{token}/pay", new { method = "bkash" });
        Assert.Equal((HttpStatusCode.BadRequest, unavailable), (pay.StatusCode, (await pay.Failure()).Error));
        var pretend = await browser.Post($"/api/test-payments/{token}", new { approve = true });
        Assert.Equal((HttpStatusCode.NotFound, "There is no test payment to finish."), (pretend.StatusCode, (await pretend.Failure()).Error));
        var unknown = await browser.Get("/api/payments/not-an-order/return?status=success");
        Assert.Equal((HttpStatusCode.NotFound, "We could not find that order."), (unknown.StatusCode, (await unknown.Failure()).Error));
    }

    [Fact]
    public async Task the_upkeep_cancels_an_abandoned_payment_and_returns_the_stock()
    {
        await using var server = await TestServer.Start(settings => settings with { Development = true });
        using var browser = server.Browser();
        var variant = await browser.VariantInStock();
        var before = await StockOf(browser, variant);
        var token = Text(await (await browser.PlaceOrder(variant, await browser.SolveCaptcha("checkout"), method: "bkash")).Read(), "token");
        await browser.Post($"/api/orders/{token}/pay", new { method = "bkash" });
        Assert.Equal(before - 1, await StockOf(browser, variant));

        server.Clock.Pass(TimeSpan.FromMinutes(29));
        await ShopApp.Upkeep(server.App.Services);
        Assert.Equal("awaiting_payment", Text(await (await browser.Get($"/api/orders/{token}")).Read(), "status"));
        server.Clock.Pass(TimeSpan.FromMinutes(2));
        await ShopApp.Upkeep(server.App.Services);
        Assert.Equal("cancelled", Text(await (await browser.Get($"/api/orders/{token}")).Read(), "status"));
        Assert.Equal(before, await StockOf(browser, variant));
    }

    private static async Task<long> StockOf(Browser browser, long variantId) =>
        (await (await browser.Get("/api/products")).Read()).EnumerateArray()
            .SelectMany(product => product.GetProperty("variants").EnumerateArray())
            .First(variant => variant.GetProperty("id").GetInt64() == variantId)
            .GetProperty("stock").GetInt64();
}
