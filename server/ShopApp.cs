using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cubby.Accounts;
using Cubby.Data;
using Cubby.Payments;
using Cubby.Security;
using Cubby.Shop;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace Cubby;

/// <summary>
/// Puts the parts together and maps addresses to them. Every request passes the security steps of diagram 08 in
/// order; routes only read the input, call a service and reply.
/// </summary>
public static class ShopApp
{
    public const string SessionCookie = "cubby_session";
    private const string AddressItem = "ip";
    private const string UserItem = "user";

    public static WebApplication Build(Settings settings, string[]? args = null, TimeProvider? clock = null, TextWriter? console = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args ?? [],
            EnvironmentName = settings.Development ? Environments.Development : Environments.Production,
            ContentRootPath = Directory.GetCurrentDirectory(),
        });
        builder.WebHost.UseUrls($"http://{settings.Host}:{settings.Port}");
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 64 * 1024;
        });
        // Requests are not logged one by one: their addresses hold order tokens, and a token opens its order.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.ConfigureHttpJsonOptions(options => Json.Configure(options.SerializerOptions));
        builder.Services.AddHttpClient();

        var db = new Database(settings.DatabasePath);
        var store = new Store(db);
        var time = clock ?? TimeProvider.System;
        var paymentClient = Providers.Client();
        Dictionary<PaymentMethod, IPaymentProvider> providers;
        try
        {
            providers = Providers.Connect(settings, paymentClient, db, time);
        }
        catch
        {
            // Keys missing or unreadable: the server does not start, and leaves nothing open.
            paymentClient.Dispose();
            db.Dispose();
            throw;
        }
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(db);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(time);
        builder.Services.AddSingleton<IReadOnlyDictionary<PaymentMethod, IPaymentProvider>>(providers);
        builder.Services.AddSingleton<ShopService>();
        builder.Services.AddSingleton<Uploads>();
        builder.Services.AddSingleton<SecurityLog>();
        builder.Services.AddSingleton<FloodProtection>();
        builder.Services.AddSingleton<LoginGuard>();
        builder.Services.AddSingleton<Captcha>();
        builder.Services.AddSingleton<Passwords>();
        builder.Services.AddSingleton<AccountService>();

        var app = builder.Build();
        app.Lifetime.ApplicationStopped.Register(db.Dispose);
        app.Lifetime.ApplicationStopped.Register(paymentClient.Dispose);
        Setup.Prepare(db, store, app.Logger);
        Setup.FirstAdmin(db, app.Services.GetRequiredService<Passwords>(), settings, console ?? Console.Out);
        foreach (var line in Providers.Describe(providers, settings)) app.Logger.LogInformation("{Payments}", line);

        var flood = app.Services.GetRequiredService<FloodProtection>();
        var policy = Headers.ContentPolicy(settings, ClientFolder());
        var https = settings.PublicUrl?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true;

        // 1. Who is asking. Only FloodProtection.ClientOf reads X-Forwarded-For.
        app.Use((context, next) =>
        {
            context.Items[AddressItem] = FloodProtection.ClientOf(context, settings.TrustedProxies).ToString();
            return next(context);
        });

        // 2. Addresses shut out for flooding get nothing more, and their connection is closed.
        app.Use(async (context, next) =>
        {
            if (flood.ShutOutUntil(Ip(context)) is { } until)
            {
                context.Response.Headers.Connection = "close";
                context.Response.Headers.RetryAfter = Seconds(until - time.GetUtcNow());
                await Reply(context, StatusCodes.Status429TooManyRequests, "Too many requests came from your network. Please try again later.");
                return;
            }
            await next(context);
        });

        // 3. Security headers on every answer. Answers from /api hold personal details, so nothing keeps a copy.
        app.Use((context, next) =>
        {
            Headers.Add(context.Response, policy, https);
            if (context.Request.Path.StartsWithSegments("/api")) context.Response.Headers.CacheControl = "no-store";
            return next(context);
        });

        // 4. Failures become { error, need? }.
        app.Use(Errors);
        app.UseRouting();

        // 5. Limits for each address, and the named limit of the route.
        app.Use((context, next) =>
        {
            flood.Block(context, Ip(context));
            return next(context);
        });

        // 6. Changes only from the shop's own pages; then who is signed in, and staff addresses for staff only.
        app.Use(Forgery);
        app.Use(WhoIsSignedIn);
        app.Use(StaffOnly);

        ServeFiles(app, settings);
        MapShop(app.MapGroup("/api"));
        MapAccounts(app.MapGroup("/api"));
        MapAdmin(app.MapGroup("/api/admin"));
        app.MapFallback(Fallback);
        return app;
    }

    /// <summary>
    /// Each minute: forgets old counts, unanswered robot checks, ended sessions and old log lines, then asks about
    /// payments whose shopper never came back and cancels orders left unpaid. The quick work goes first, as a slow
    /// provider can hold up the rest.
    /// </summary>
    public static async Task Upkeep(IServiceProvider services)
    {
        services.GetRequiredService<FloodProtection>().Sweep();
        services.GetRequiredService<LoginGuard>().Sweep();
        services.GetRequiredService<Captcha>().Sweep();
        services.GetRequiredService<AccountService>().Sweep();
        services.GetRequiredService<SecurityLog>().Sweep();
        await services.GetRequiredService<ShopService>().SettleUnpaid();
    }

    private static void MapShop(RouteGroupBuilder api)
    {
        api.MapGet("/shop", (ShopService shop) => shop.Settings());
        api.MapGet("/products", (HttpRequest request, ShopService shop) => shop.Catalogue(CatalogueQuery.Read(request.Query)));
        api.MapGet("/products/{slug}", (string slug, ShopService shop) => shop.Product(slug));
        api.MapPost("/quote", async (HttpRequest request, ShopService shop) =>
        {
            var input = QuoteInput.Read(await Body(request));
            return shop.Quote(input.Items, input.Coupon, input.District);
        });
        api.MapGet("/payment-methods", (ShopService shop) => shop.PaymentMethods());

        api.MapPost("/orders", async (HttpContext context, ShopService shop, Captcha captcha) =>
        {
            var body = await Body(context.Request);
            var input = OrderInput.Read(body);
            // A doubled request gets the order the first one placed. The first one used up the robot check.
            if (shop.Repeated(input.RequestKey) is { } earlier) return Results.Json(earlier, Json.Options);
            await captcha.Check(Inputs.CaptchaAnswer(new Inputs.Fields(body)["captcha"]), "checkout", Ip(context), context.RequestAborted);
            return Results.Json(shop.PlaceOrder(input, CurrentUser(context)), Json.Options, statusCode: StatusCodes.Status201Created);
        }).Limited(RouteLimit.Orders);
        api.MapGet("/orders/{token}", (string token, ShopService shop) => shop.OrderByToken(token));
        api.MapPost("/orders/{token}/cancel", (string token, ShopService shop) => shop.CancelByCustomer(token));
        api.MapGet("/my/orders", (HttpContext context, ShopService shop) => shop.MyOrders(CurrentUser(context)));

        // Payments: diagram 05. Each of these may ask a provider, so they share the payments limit.
        api.MapPost("/orders/{token}/pay", async (string token, HttpContext context, ShopService shop) =>
            await shop.StartPayment(token, PayInput.Read(await Body(context.Request)), ReturnAddresses(context))).Limited(RouteLimit.Payments);
        api.MapPost("/orders/{token}/check", (string token, ShopService shop) => shop.CheckPayment(token)).Limited(RouteLimit.Payments);
        // The provider's page sends the shopper's browser here. What it says is only a hint; the page then shows the
        // order, and says whether the payment arrived.
        api.MapGet("/payments/{token}/return", async (string token, HttpContext context, ShopService shop) =>
            BackToOrder(await shop.PaymentReturned(token, ReturnQuery.Read(context.Request.Query)))).Limited(RouteLimit.Payments);
        api.MapGet("/payments/{token}/cancel", async (string token, HttpContext context, ShopService shop) =>
            BackToOrder(await shop.PaymentReturned(token, ReturnQuery.Read(context.Request.Query), cancelled: true))).Limited(RouteLimit.Payments);
        // The pretend payment page. Without the pretend provider, as in production, it finds nothing to finish.
        api.MapPost("/test-payments/{token}", async (string token, HttpContext context, ShopService shop) =>
            await shop.FinishTestPayment(token, TestPaymentInput.Read(await Body(context.Request)))).Limited(RouteLimit.Payments);
    }

    private static IResult BackToOrder(PublicOrder order) => Results.Redirect($"/order/{order.Token}?from=payment");

    /// <summary>Where providers send the shopper back: the shop's public address, or the one this request came to.</summary>
    private static PaymentContext ReturnAddresses(HttpContext context)
    {
        var site = context.RequestServices.GetRequiredService<Settings>().PublicUrl ?? $"{context.Request.Scheme}://{context.Request.Host}";
        return new PaymentContext(Ip(context), token => ($"{site}/api/payments/{token}/return", $"{site}/api/payments/{token}/cancel"));
    }

    private static void MapAccounts(RouteGroupBuilder api)
    {
        // A guest gets the JSON null; an empty answer would not read as JSON.
        api.MapGet("/session", (HttpContext context) =>
            CurrentUser(context) is { } user ? Results.Json(user, Json.Options) : Results.Text("null", "application/json"));
        api.MapGet("/captcha", (HttpContext context, Captcha captcha) => captcha.Ask(CaptchaInput.Read(context.Request.Query), Ip(context)))
            .Limited(RouteLimit.Captchas);

        api.MapPost("/account/register", async (HttpContext context, AccountService accounts, Captcha captcha) =>
        {
            var input = RegisterInput.Read(await Body(context.Request));
            await captcha.Check(input.Captcha, "register", Ip(context), context.RequestAborted);
            var signedIn = await accounts.Register(input);
            KeepSession(context, signedIn);
            return Results.Json(signedIn.User, Json.Options, statusCode: StatusCodes.Status201Created);
        }).Limited(RouteLimit.Accounts);

        api.MapPost("/account/sign-in", async (HttpContext context, AccountService accounts, LoginGuard guard, Captcha captcha) =>
        {
            var input = SignInInput.Read(await Body(context.Request));
            var ip = Ip(context);
            guard.Check(ip, input.Email);
            if (guard.NeedsCaptcha(ip, input.Email)) await captcha.Check(input.Captcha, "sign-in", ip, context.RequestAborted);
            var signedIn = await accounts.SignIn(input, ip);
            KeepSession(context, signedIn);
            return signedIn.User;
        }).Limited(RouteLimit.SignIns);

        api.MapPost("/account/sign-out", (HttpContext context, AccountService accounts) =>
        {
            accounts.SignOut(context.Request.Cookies[SessionCookie]);
            context.Response.Cookies.Delete(SessionCookie, CookieOptions(context, null));
            return Results.NoContent();
        });

        api.MapPost("/account/password", async (HttpContext context, AccountService accounts) =>
        {
            var input = PasswordInput.Read(await Body(context.Request));
            await accounts.ChangePassword(CurrentUser(context), input.Current, input.Next, context.Request.Cookies[SessionCookie], Ip(context));
            return Results.NoContent();
        }).Limited(RouteLimit.SignIns);
    }

    /// <summary>Staff addresses. StaffOnly has checked the user before any of these reads its input; each service checks again.</summary>
    private static void MapAdmin(RouteGroupBuilder admin)
    {
        admin.MapGet("/dashboard", (HttpContext context, ShopService shop) => shop.Dashboard(CurrentUser(context), DaysInput.Read(context.Request.Query)));

        admin.MapPut("/settings", async (HttpContext context, ShopService shop) =>
        {
            var saved = shop.SaveSettings(CurrentUser(context), SettingsInput.Read(await Body(context.Request)));
            Note(context, "shop settings saved", saved.Open ? "shop open" : "shop closed");
            return saved;
        });

        admin.MapGet("/coupons", (HttpContext context, ShopService shop) => shop.Coupons(CurrentUser(context)));
        admin.MapPut("/coupons", async (HttpContext context, ShopService shop) =>
        {
            var coupon = CouponInput.Read(await Body(context.Request));
            shop.SaveCoupon(CurrentUser(context), coupon);
            Note(context, "coupon saved", $"{coupon.Code}, {coupon.PercentOff}% off");
            return Results.NoContent();
        });
        admin.MapDelete("/coupons/{code}", (string code, HttpContext context, ShopService shop) =>
        {
            shop.DeleteCoupon(CurrentUser(context), code);
            Note(context, "coupon deleted", code);
            return Results.NoContent();
        });

        admin.MapGet("/customers", (HttpContext context, ShopService shop) => shop.Customers(CurrentUser(context)));

        admin.MapGet("/staff", (HttpContext context, AccountService accounts) => accounts.Staff(CurrentUser(context)));
        admin.MapPost("/staff", async (HttpContext context, AccountService accounts) =>
        {
            var member = await accounts.AddStaff(CurrentUser(context), NewStaffInput.Read(await Body(context.Request)), Ip(context));
            return Results.Json(member, Json.Options, statusCode: StatusCodes.Status201Created);
        }).Limited(RouteLimit.SignIns);
        admin.MapDelete("/staff/{id:long}", (long id, HttpContext context, AccountService accounts) =>
            accounts.RemoveStaff(CurrentUser(context), id, Ip(context)));

        admin.MapGet("/products", (HttpContext context, ShopService shop) => shop.AllProducts(CurrentUser(context)));
        admin.MapPost("/products", async (HttpContext context, ShopService shop) =>
        {
            var product = shop.SaveProduct(CurrentUser(context), ProductCheck.Read(await Body(context.Request)));
            Note(context, "product saved", product.Name);
            return product;
        });

        admin.MapGet("/orders", (HttpContext context, ShopService shop) => shop.AllOrders(CurrentUser(context), OrderQuery.Read(context.Request.Query)));
        admin.MapPost("/orders/{id:long}/status", async (long id, HttpContext context, ShopService shop) =>
        {
            var order = await shop.MoveOrder(CurrentUser(context), id, MoveInput.Read(await Body(context.Request)));
            Note(context, "order moved", $"{order.Number} to {Json.Name(order.Status)}");
            return order;
        });
        admin.MapPost("/orders/{id:long}/refunded", (long id, HttpContext context, ShopService shop) =>
        {
            var order = shop.MarkRefunded(CurrentUser(context), id);
            Note(context, "refund marked done", order.Number);
            return order;
        });

        admin.MapGet("/security", (HttpContext context, AccountService accounts, Captcha captcha) => accounts.Security(CurrentUser(context), captcha.Kind));
        admin.MapPost("/two-step/start", (HttpContext context, AccountService accounts) => accounts.OfferTwoStep(CurrentUser(context)));
        admin.MapPost("/two-step/confirm", async (HttpContext context, AccountService accounts) =>
        {
            accounts.ConfirmTwoStep(CurrentUser(context), CodeInput.Read(await Body(context.Request)), Ip(context));
            return Results.NoContent();
        }).Limited(RouteLimit.SignIns);
        admin.MapPost("/two-step/stop", async (HttpContext context, AccountService accounts) =>
        {
            accounts.StopTwoStep(CurrentUser(context), CodeInput.Read(await Body(context.Request)), Ip(context));
            return Results.NoContent();
        }).Limited(RouteLimit.SignIns);

        // The file itself is the body, so this is the one change that is not JSON.
        admin.MapPost("/uploads", async (HttpContext context, Uploads uploads) =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = Uploads.MostBytes + 1;
            var saved = await uploads.Save(CurrentUser(context), context.Request.Body, context.RequestAborted);
            Note(context, "file uploaded", saved.Path);
            return Results.Json(saved, Json.Options, statusCode: StatusCodes.Status201Created);
        }).Limited(RouteLimit.Uploads).WithMetadata(new TakesFile());
    }

    /// <summary>The shopper's address, as step 1 found it.</summary>
    public static string Ip(HttpContext context) => context.Items[AddressItem] as string ?? "";

    /// <summary>The signed-in user, or null for a guest.</summary>
    public static User? CurrentUser(HttpContext context) => context.Items[UserItem] as User;

    /// <summary>Writes a staff change to the security log.</summary>
    public static void Note(HttpContext context, string kind, string? detail = null) =>
        context.RequestServices.GetRequiredService<SecurityLog>().Add(kind, CurrentUser(context)?.Email, Ip(context), detail);

    /// <summary>The JSON body of a request.</summary>
    public static async Task<JsonElement> Body(HttpRequest request)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, default, request.HttpContext.RequestAborted);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw Inputs.Bad(Inputs.Unreadable);
        }
    }

    /// <summary>
    /// A change must come from the shop's own pages: browsers say so in Sec-Fetch-Site, and older ones in Origin. A page
    /// on another site cannot make a signed-in shopper's browser change anything here. Bodies must be JSON.
    /// </summary>
    private static Task Forgery(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        if (!request.Path.StartsWithSegments("/api") || HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            return next(context);
        if (!FromShopPages(request, context.RequestServices.GetRequiredService<Settings>().PublicUrl))
            throw new ShopException(StatusCodes.Status403Forbidden, "This request did not come from the shop's own pages. Reload the page and try again.");
        var hasBody = context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody ?? true;
        if (hasBody && !request.HasJsonContentType() && context.GetEndpoint()?.Metadata.GetMetadata<TakesFile>() is null)
            throw new ShopException(StatusCodes.Status415UnsupportedMediaType, "The shop takes JSON here.");
        return next(context);
    }

    public static bool FromShopPages(HttpRequest request, string? publicUrl)
    {
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0) return site == "same-origin";
        var origin = request.Headers.Origin.ToString();
        if (origin.Length == 0) return false;
        return string.Equals(origin, publicUrl, StringComparison.OrdinalIgnoreCase)
            || string.Equals(origin, $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase);
    }

    private static Task WhoIsSignedIn(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments("/api") && context.Request.Cookies[SessionCookie] is { } token)
            context.Items[UserItem] = context.RequestServices.GetRequiredService<AccountService>().UserForSession(token);
        return next(context);
    }

    /// <summary>Hiding a link in the page is not protection: staff addresses refuse everyone else before reading anything.</summary>
    private static Task StaffOnly(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments("/api/admin")) ShopService.RequireAdmin(CurrentUser(context));
        return next(context);
    }

    /// <summary>The session cookie: out of reach of scripts, and sent only over HTTPS when the shop has it.</summary>
    private static void KeepSession(HttpContext context, SignedIn signedIn) =>
        context.Response.Cookies.Append(SessionCookie, signedIn.Token, CookieOptions(context, signedIn.Expires));

    private static CookieOptions CookieOptions(HttpContext context, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = context.RequestServices.GetRequiredService<Settings>().PublicUrl?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true,
        Path = "/",
        Expires = expires,
        IsEssential = true,
    };

    /// <summary>Expected failures become their status and message; anything else is logged and hidden.</summary>
    private static async Task Errors(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (ShopException error) when (!context.Response.HasStarted)
        {
            if (error.RetryAfter is { } wait) context.Response.Headers.RetryAfter = Seconds(wait);
            await Reply(context, error.Status, error.Message, error.Need);
        }
        catch (BadHttpRequestException error) when (!context.Response.HasStarted)
        {
            var tooBig = error.StatusCode == StatusCodes.Status413PayloadTooLarge;
            await Reply(context, error.StatusCode, tooBig ? "That is too big to send." : Inputs.Unreadable);
        }
        catch (Exception error) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            // The route's pattern, not the address: addresses hold order tokens.
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "a file";
            context.RequestServices.GetRequiredService<ILogger<ShopService>>()
                .LogError(error, "Failed: {Method} {Route}", context.Request.Method, route);
            await Reply(context, StatusCodes.Status500InternalServerError, "Something went wrong on our side. Please try again.");
        }
    }

    public static Task Reply(HttpContext context, int status, string message, string? need = null)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new ErrorReply(message, need), Json.Options);
    }

    /// <summary>Every failure is sent as { error, need? }.</summary>
    private sealed record ErrorReply(string Error, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Need);

    /// <summary>Marks the route whose body is a file.</summary>
    private sealed class TakesFile;

    private static RouteHandlerBuilder Limited(this RouteHandlerBuilder route, RouteLimit limit) => route.WithMetadata(new LimitedBy(limit));

    private static string Seconds(TimeSpan wait) => Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

    /// <summary>The built pages, from client/ beside the server or client/dist in the project, and the uploaded files.</summary>
    private static void ServeFiles(WebApplication app, Settings settings)
    {
        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".glb"] = "model/gltf-binary";
        types.Mappings[".webp"] = "image/webp";
        Directory.CreateDirectory(settings.UploadsDir);
        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = "/uploads",
            FileProvider = new PhysicalFileProvider(Path.GetFullPath(settings.UploadsDir)),
            ContentTypeProvider = types,
            ServeUnknownFileTypes = false,
        });
        if (ClientFolder() is { } client)
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(client),
                ContentTypeProvider = types,
                // Built scripts and styles carry a fingerprint in their names, so they never change.
                OnPrepareResponse = file => file.Context.Response.Headers.CacheControl =
                    file.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
            });
    }

    public static string? ClientFolder() =>
        new[] { Path.Combine(AppContext.BaseDirectory, "client"), Path.Combine(Directory.GetCurrentDirectory(), "client", "dist") }
            .Select(Path.GetFullPath)
            .FirstOrDefault(folder => File.Exists(Path.Combine(folder, "index.html")));

    /// <summary>Unknown API addresses get a JSON 404; every other page address gets the app, which shows the page.</summary>
    private static async Task Fallback(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/uploads"))
        {
            await Reply(context, StatusCodes.Status404NotFound, "There is nothing at this address.");
            return;
        }
        var client = ClientFolder();
        if (client is null || !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.SendFileAsync(Path.Combine(client, "index.html"));
    }
}
