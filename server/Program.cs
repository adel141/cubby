using Cubby;
using Cubby.Accounts;
using Cubby.Data;
using Cubby.Security;
using Microsoft.Extensions.Logging.Abstractions;

// Starts the shop. The first start makes data/shop.db, fills it with the samples and prints the staff sign-in once.
var settings = Settings.Load(Directory.GetCurrentDirectory());

// For staff who lost their phone: dotnet run --project server -- two-step-off someone@example.com
if (args is ["two-step-off", .. var rest])
{
    if (rest is not [var email])
    {
        Console.Error.WriteLine("Write it as: two-step-off someone@example.com");
        return 2;
    }
    if (!File.Exists(settings.DatabasePath))
    {
        Console.Error.WriteLine($"There is no shop database at {settings.DatabasePath}.");
        return 1;
    }
    using var db = new Database(settings.DatabasePath);
    var log = new SecurityLog(db, TimeProvider.System, NullLogger<SecurityLog>.Instance);
    var address = email.Trim().ToLowerInvariant();
    var done = AccountService.TurnOffTwoStep(db, log, address);
    Console.WriteLine(done ? $"Two-step sign-in is now off for {address}." : $"No account {address} has two-step sign-in on.");
    return done ? 0 : 1;
}

var app = ShopApp.Build(settings, args);
var upkeep = Upkeep(app);
await app.RunAsync();
await upkeep;
return 0;

// Each minute, while the server runs.
static async Task Upkeep(WebApplication app)
{
    using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
    try
    {
        while (await timer.WaitForNextTickAsync(app.Lifetime.ApplicationStopping))
        {
            try
            {
                await ShopApp.Upkeep(app.Services);
            }
            catch (Exception error)
            {
                app.Logger.LogError(error, "The upkeep failed");
            }
        }
    }
    catch (OperationCanceledException)
    {
        // The server is stopping.
    }
}
