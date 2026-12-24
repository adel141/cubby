using Cubby;

// Starts the shop. The first start makes data/shop.db and fills it with the samples.
var settings = Settings.Load(Directory.GetCurrentDirectory());
var app = ShopApp.Build(settings, args);
app.Run();
