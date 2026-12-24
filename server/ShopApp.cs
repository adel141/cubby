using System.Text.Json;
using System.Text.Json.Serialization;
using Cubby.Data;
using Cubby.Payments;
using Cubby.Shop;
using Microsoft.Extensions.FileProviders;

namespace Cubby;

/// <summary>Puts the parts together and maps addresses to them. Routes only read the input, call ShopService and reply.</summary>
public static class ShopApp
{
    public static WebApplication Build(Settings settings, string[]? args = null, TimeProvider? clock = null)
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
        builder.Services.ConfigureHttpJsonOptions(options => Json.Configure(options.SerializerOptions));

        var db = new Database(settings.DatabasePath);
        var store = new Store(db);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(db);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(clock ?? TimeProvider.System);
        builder.Services.AddSingleton<IReadOnlyDictionary<PaymentMethod, IPaymentProvider>>(new Dictionary<PaymentMethod, IPaymentProvider>());
        builder.Services.AddSingleton<ShopService>();

        var app = builder.Build();
        app.Lifetime.ApplicationStopped.Register(db.Dispose);
        Setup.Prepare(db, store, app.Logger);

        app.Use(Errors);
        ServeFiles(app, settings);
        MapShop(app.MapGroup("/api"));
        app.MapFallback(Fallback);
        return app;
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

        api.MapPost("/orders", async (HttpContext context, ShopService shop) =>
        {
            var input = OrderInput.Read(await Body(context.Request));
            // A doubled request gets the order the first one placed.
            if (shop.Repeated(input.RequestKey) is { } earlier) return Results.Json(earlier, Json.Options);
            return Results.Json(shop.PlaceOrder(input, CurrentUser(context)), Json.Options, statusCode: StatusCodes.Status201Created);
        });
        api.MapGet("/orders/{token}", (string token, ShopService shop) => shop.OrderByToken(token));
        api.MapPost("/orders/{token}/cancel", (string token, ShopService shop) => shop.CancelByCustomer(token));
        api.MapGet("/my/orders", (HttpContext context, ShopService shop) => shop.MyOrders(CurrentUser(context)));
    }

    /// <summary>The signed-in user. Accounts come with sign-in; until then everyone is a guest.</summary>
    private static User? CurrentUser(HttpContext context) => context.Items["user"] as User;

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

    /// <summary>Expected failures become their status and message; anything else is logged and hidden.</summary>
    private static async Task Errors(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (ShopException error) when (!context.Response.HasStarted)
        {
            await Reply(context, error.Status, error.Message, error.Need);
        }
        catch (BadHttpRequestException error) when (!context.Response.HasStarted)
        {
            var tooBig = error.StatusCode == StatusCodes.Status413PayloadTooLarge;
            await Reply(context, error.StatusCode, tooBig ? "That is too big to send." : Inputs.Unreadable);
        }
        catch (Exception error) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            context.RequestServices.GetRequiredService<ILogger<ShopService>>()
                .LogError(error, "Failed: {Method} {Path}", context.Request.Method, context.Request.Path);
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

    /// <summary>The built pages, from client/ beside the server or client/dist in the project, and the uploaded files.</summary>
    private static void ServeFiles(WebApplication app, Settings settings)
    {
        Directory.CreateDirectory(settings.UploadsDir);
        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = "/uploads",
            FileProvider = new PhysicalFileProvider(Path.GetFullPath(settings.UploadsDir)),
            ServeUnknownFileTypes = false,
        });
        if (ClientFolder() is { } client) app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(client) });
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
