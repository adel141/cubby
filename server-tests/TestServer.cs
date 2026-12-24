using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Cubby.Data;
using Cubby.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Cubby.Tests;

/// <summary>A real shop server on a free port, over a new data folder, for tests that go through HTTP.</summary>
public sealed class TestServer : IAsyncDisposable
{
    public const string AdminEmail = "admin@example.com";
    public const string AdminPassword = "tea cups on the top shelf";

    public WebApplication App { get; }
    public Uri Address { get; }
    public TestClock Clock { get; }
    private readonly string folder;

    private TestServer(WebApplication app, Uri address, TestClock clock, string folder)
    {
        App = app;
        Address = address;
        Clock = clock;
        this.folder = folder;
    }

    public static async Task<TestServer> Start(Func<Settings, Settings>? change = null, Limits? limits = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "cubby-tests", Guid.NewGuid().ToString("N"));
        var settings = new Settings
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDir = folder,
            AdminEmail = AdminEmail,
            AdminPassword = AdminPassword,
            PasswordIterations = 1000,
        };
        if (change is not null) settings = change(settings);
        // Starts at the real time, so the cookies' own end dates, which the HTTP client checks, are in the future.
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var app = ShopApp.Build(settings, ["--Logging:LogLevel:Default=Warning"], clock, TextWriter.Null);
        if (limits is not null) app.Services.GetRequiredService<FloodProtection>().Configure(limits);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new TestServer(app, new Uri(address), clock, folder);
    }

    public T Service<T>() where T : notnull => App.Services.GetRequiredService<T>();

    /// <summary>The address pages of this shop say they come from, as in the Origin header.</summary>
    public string Origin => Address.GetLeftPart(UriPartial.Authority);

    /// <summary>One browser on the shop's own pages. It keeps its cookies.</summary>
    public Browser Browser(string? forwardedFor = null, bool fromShopPages = true) => new(this, forwardedFor, fromShopPages);

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left for the system to clear.
        }
    }
}

public sealed class Browser : IDisposable
{
    private readonly HttpClient client;

    public CookieContainer Cookies { get; } = new();

    public Browser(TestServer server, string? forwardedFor, bool fromShopPages)
    {
        client = new HttpClient(new HttpClientHandler { CookieContainer = Cookies, UseCookies = true, AllowAutoRedirect = false })
        {
            BaseAddress = server.Address,
        };
        if (fromShopPages) client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        if (forwardedFor is not null) client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
    }

    public Task<HttpResponseMessage> Get(string path) => client.GetAsync(path);

    public Task<HttpResponseMessage> Post(string path, object? body = null) => client.PostAsync(path, body is null ? null : AsJson(body));

    public Task<HttpResponseMessage> Put(string path, object body) => client.PutAsync(path, AsJson(body));

    public Task<HttpResponseMessage> Delete(string path) => client.DeleteAsync(path);

    public Task<HttpResponseMessage> Send(HttpRequestMessage request) => client.SendAsync(request);

    /// <summary>A body sent exactly as given.</summary>
    public Task<HttpResponseMessage> PostRaw(string path, byte[] body, string contentType)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return client.PostAsync(path, content);
    }

    public async Task<HttpResponseMessage> SignIn(string email, string password, string? code = null, string? captcha = null) =>
        await Post("/api/account/sign-in", new { email, password, code, captcha });

    public async Task<HttpResponseMessage> SignInAsAdmin() => await SignIn(TestServer.AdminEmail, TestServer.AdminPassword);

    /// <summary>A new customer account, made through the robot check.</summary>
    public async Task<JsonElement> Register(string email, string name = "Rahim Uddin", string password = "mango season in rajshahi")
    {
        var response = await Post("/api/account/register", new { name, email, password, captcha = await SolveCaptcha("register") });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Read();
    }

    /// <summary>Asks for a robot check and solves its puzzles, as robotCheck.ts does in the page.</summary>
    public async Task<string> SolveCaptcha(string purpose)
    {
        var challenge = await (await Get($"/api/captcha?purpose={purpose}")).Read();
        Assert.Equal("box", challenge.GetProperty("kind").GetString());
        var token = challenge.GetProperty("token").GetString()!;
        var numbers = new List<string>();
        for (var puzzle = 0; puzzle < challenge.GetProperty("puzzles").GetInt32(); puzzle++)
            for (var n = 0; ; n++)
            {
                var number = n.ToString(CultureInfo.InvariantCulture);
                if (!Captcha.Solves(token, puzzle, number)) continue;
                numbers.Add(number);
                break;
            }
        return $"{token}~{string.Join(',', numbers)}";
    }

    /// <summary>A colour of a product that is in stock.</summary>
    public async Task<long> VariantInStock()
    {
        var products = await (await Get("/api/products")).Read();
        return products.EnumerateArray()
            .SelectMany(product => product.GetProperty("variants").EnumerateArray())
            .First(variant => variant.GetProperty("stock").GetInt64() > 5)
            .GetProperty("id").GetInt64();
    }

    public async Task<HttpResponseMessage> PlaceOrder(long variantId, string? captcha, string? requestKey = null, string method = "cash_on_delivery") =>
        await Post("/api/orders", NewOrder(variantId, captcha, requestKey, method));

    public static object NewOrder(long variantId, string? captcha, string? requestKey = null, string method = "cash_on_delivery") => new
    {
        items = new[] { new { variantId, qty = 1 } },
        email = "shopper@example.com",
        address = new { name = "Rahim Uddin", phone = "01712345678", line1 = "House 4, Road 2", area = "Dhanmondi", district = "Dhaka" },
        paymentMethod = method,
        requestKey = requestKey ?? Guid.NewGuid().ToString(),
        captcha,
    };

    private static StringContent AsJson(object body) => new(JsonSerializer.Serialize(body, Json.Options), Encoding.UTF8, "application/json");

    public void Dispose() => client.Dispose();
}

public static class Responses
{
    public static async Task<JsonElement> Read(this HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>The error message and need of a failure.</summary>
    public static async Task<(string Error, string? Need)> Failure(this HttpResponseMessage response)
    {
        var body = await response.Read();
        return (body.GetProperty("error").GetString()!, body.TryGetProperty("need", out var need) ? need.GetString() : null);
    }
}
