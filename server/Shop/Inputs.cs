using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cubby.Data;

namespace Cubby.Shop;

// Checks for everything that comes in from a page. core/schemas.ts makes the same checks with the same messages
// for the demo. A check reads the fields in the order of the form and stops at the first problem, with a
// ShopException(400) whose message is shown to shoppers. Nothing the page sends is trusted further than this.

/// <summary>The pieces the checks are made of.</summary>
public static partial class Inputs
{
    /// <summary>For fields a page always sends correctly: only a changed page or a script gets this.</summary>
    public const string Unreadable = "Something in the form could not be read. Reload the page and try again.";

    public const string CartUnreadable = "Your cart could not be read. Please reload the page.";

    public static ShopException Bad(string message) => new(400, message);

    /// <summary>The fields of a JSON object. A missing field and null are the same.</summary>
    public readonly struct Fields(JsonElement element)
    {
        public JsonElement? this[string name] =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                ? value
                : null;
    }

    public static string? String(JsonElement? value) => value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    public static string Text(JsonElement? value, string label, int max = 120)
    {
        var text = String(value)?.Trim() ?? "";
        if (text.Length == 0) throw Bad($"{label} is required.");
        if (text.Length > max) throw Bad($"{label} is too long.");
        return text;
    }

    public static string OptionalText(JsonElement? value, string label, int max)
    {
        var text = String(value)?.Trim() ?? "";
        if (text.Length > max) throw Bad($"{label} is too long.");
        return text;
    }

    public static long Int(JsonElement? value, string message, long min, long max)
    {
        if (value is not { ValueKind: JsonValueKind.Number } number || !number.TryGetInt64(out var n) || n < min || n > max)
            throw Bad(message);
        return n;
    }

    /// <summary>A whole number between min and max, as core/schemas.ts says it: "Low stock must be between 0 and 1,000."</summary>
    public static long Between(JsonElement? value, string label, long min, long max) =>
        Int(value, $"{label} must be between {min} and {max.ToString("N0", CultureInfo.InvariantCulture)}.", min, max);

    public static bool Bool(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Bad(Unreadable),
    };

    public static T Choice<T>(JsonElement? value, string message) where T : struct, Enum =>
        Json.TryParse<T>(String(value), out var choice) ? choice : throw Bad(message);

    public static string Email(JsonElement? value)
    {
        var email = String(value)?.Trim().ToLowerInvariant() ?? "";
        if (email.Length > 200 || !EmailPattern().IsMatch(email)) throw Bad("Enter a valid email address.");
        return email;
    }

    /// <summary>A Bangladeshi mobile number. Spaces, dashes and +88 are dropped, so 01712-345678 and +8801712345678 both work.</summary>
    public static string Phone(JsonElement? value)
    {
        var phone = PhoneLeader().Replace(PhoneGaps().Replace(String(value) ?? "", ""), "");
        if (!PhonePattern().IsMatch(phone)) throw Bad("Enter a Bangladeshi mobile number, such as 01712 345678.");
        return phone;
    }

    /// <summary>A way to pay. A new provider is added here and to PaymentMethod in Types.cs.</summary>
    public static PaymentMethod Method(JsonElement? value) => Choice<PaymentMethod>(value, "Choose how to pay.");

    public static string District(JsonElement? value)
    {
        var district = String(value);
        return district is not null && Rules.Districts.Contains(district) ? district : throw Bad("Choose a district.");
    }

    public static string? CouponCode(JsonElement? value)
    {
        if (value is null) return null;
        var code = String(value)?.Trim().ToUpperInvariant() ?? throw Bad("That code is not valid.");
        if (code.Length > 40) throw Bad("That code is not valid.");
        return code.Length == 0 ? null : code;
    }

    public static CartItem[] Cart(JsonElement? value, bool forOrder)
    {
        if (value is not { ValueKind: JsonValueKind.Array } list) throw Bad(CartUnreadable);
        if (forOrder && list.GetArrayLength() == 0) throw Bad("Your cart is empty.");
        if (list.GetArrayLength() > 50) throw Bad(CartUnreadable);
        return
        [
            .. list.EnumerateArray().Select(item =>
            {
                var fields = new Fields(item);
                return new CartItem(Int(fields["variantId"], CartUnreadable, 1, MaxSafeInteger), Int(fields["qty"], CartUnreadable, 1, 99));
            }),
        ];
    }

    public static string RequestKey(JsonElement? value)
    {
        var key = String(value) ?? "";
        return UuidPattern().IsMatch(key) ? key : throw Bad("Please reload the page and try again.");
    }

    public static long? Id(JsonElement? value) => value is null ? null : Int(value, Unreadable, 1, MaxSafeInteger);

    /// <summary>A password being chosen. Passwords are never trimmed.</summary>
    public static string NewPassword(JsonElement? value)
    {
        var password = String(value) ?? "";
        if (password.Length < 10) throw Bad("Use at least 10 characters for the password.");
        if (password.Length > 200) throw Bad("Use at most 200 characters for the password.");
        return password;
    }

    /// <summary>A password being checked.</summary>
    public static string Password(JsonElement? value, string missing)
    {
        var password = String(value) ?? "";
        if (password.Length == 0) throw Bad(missing);
        if (password.Length > 200) throw Bad("Use at most 200 characters for the password.");
        return password;
    }

    /// <summary>The six digits from an authenticator app. Spaces are dropped.</summary>
    public static string Code(JsonElement? value)
    {
        var code = (String(value) ?? "").Replace(" ", "", StringComparison.Ordinal);
        return CodeDigits().IsMatch(code) ? code : throw Bad("Enter the 6-digit code from the app.");
    }

    /// <summary>The robot check's answer, or null when there is none. Captcha decides whether it is right.</summary>
    public static string? CaptchaAnswer(JsonElement? value) => String(value) is { Length: > 0 and <= 4096 } answer ? answer : null;

    public static string[] List(JsonElement? value, int max, string tooMany, Func<JsonElement?, string> each)
    {
        if (value is null) return [];
        if (value is not { ValueKind: JsonValueKind.Array } list) throw Bad(Unreadable);
        if (list.GetArrayLength() > max) throw Bad(tooMany);
        return [.. list.EnumerateArray().Select(item => each(item))];
    }

    private const long MaxSafeInteger = 9_007_199_254_740_991;

    // The same patterns as zod's and core/schemas.ts. Digits are written as 0-9: in .NET, \d would accept Bengali digits too.
    [GeneratedRegex(@"^(?:[A-Za-z0-9_'+\-]+\.)*[A-Za-z0-9_'+\-]*[A-Za-z0-9_+-]@(?:[A-Za-z0-9][A-Za-z0-9\-]*\.)+[A-Za-z]{2,}\z")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"[\s-]")]
    private static partial Regex PhoneGaps();

    [GeneratedRegex(@"^\+?88")]
    private static partial Regex PhoneLeader();

    [GeneratedRegex(@"^01[3-9][0-9]{8}\z")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"^([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[1-8][0-9a-fA-F]{3}-[89abAB][0-9a-fA-F]{3}-[0-9a-fA-F]{12}|00000000-0000-0000-0000-000000000000|ffffffff-ffff-ffff-ffff-ffffffffffff)\z")]
    private static partial Regex UuidPattern();

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*\z")]
    internal static partial Regex SlugPattern();

    [GeneratedRegex(@"^/(models|uploads)/[A-Za-z0-9_-]+\.glb\z")]
    internal static partial Regex ModelPattern();

    [GeneratedRegex(@"^/(products|uploads)/[A-Za-z0-9_-]+\.(webp|jpg|png)\z")]
    internal static partial Regex PicturePattern();

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}\z")]
    internal static partial Regex ColourPattern();

    [GeneratedRegex(@"^[A-Z0-9]{3,20}\z")]
    internal static partial Regex CodePattern();

    [GeneratedRegex(@"^[0-9]{6}\z")]
    private static partial Regex CodeDigits();
}

/// <summary>POST /api/quote</summary>
public sealed record QuoteInput(CartItem[] Items, string? Coupon, string? District)
{
    public static QuoteInput Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        return new(
            Inputs.Cart(fields["items"], forOrder: false),
            Inputs.CouponCode(fields["coupon"]),
            fields["district"] is null ? null : Inputs.District(fields["district"]));
    }
}

/// <summary>POST /api/orders</summary>
public sealed record OrderInput(CartItem[] Items, string? Coupon, string Email, Address Address, PaymentMethod PaymentMethod, string RequestKey)
{
    public static OrderInput Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        var items = Inputs.Cart(fields["items"], forOrder: true);
        var coupon = Inputs.CouponCode(fields["coupon"]);
        var email = Inputs.Email(fields["email"]);
        var address = new Inputs.Fields(fields["address"] ?? default);
        var name = Inputs.Text(address["name"], "Name");
        var phone = Inputs.Phone(address["phone"]);
        var line1 = Inputs.Text(address["line1"], "Address");
        var area = Inputs.Text(address["area"], "Area");
        var district = Inputs.District(address["district"]);
        return new(items, coupon, email, new Address(name, phone, line1, area, district), Inputs.Method(fields["paymentMethod"]), Inputs.RequestKey(fields["requestKey"]));
    }
}

/// <summary>POST /api/orders/:token/pay, as payInput in core/schemas.ts.</summary>
public static class PayInput
{
    public static PaymentMethod Read(JsonElement body) => Inputs.Method(new Inputs.Fields(body)["method"]);
}

/// <summary>POST /api/test-payments/:token: the shopper's answer on the pretend payment page.</summary>
public static class TestPaymentInput
{
    public static bool Read(JsonElement body) => Inputs.Bool(new Inputs.Fields(body)["approve"]);
}

/// <summary>
/// GET /api/payments/:token/return. Whoever sends it can write anything here, so it is only a hint for ShopService.
/// The first value of each name is kept, and only what a provider could have sent.
/// </summary>
public static class ReturnQuery
{
    public static IReadOnlyDictionary<string, string> Read(IQueryCollection query) =>
        query.Where(pair => pair.Key.Length <= 40 && pair.Value.Count > 0 && pair.Value[0] is { Length: <= 300 })
            .Take(20)
            .ToDictionary(pair => pair.Key, pair => pair.Value[0]!, StringComparer.Ordinal);
}

/// <summary>GET /api/products</summary>
public sealed record CatalogueQuery(string? Search, Category? Category, string Sort, bool InStock)
{
    public static readonly string[] Sorts = ["featured", "price-asc", "price-desc", "name"];

    public static CatalogueQuery Read(IQueryCollection query)
    {
        var search = query["search"].ToString().Trim();
        if (search.Length > 100) throw Inputs.Bad("That search is too long.");
        var category = query["category"].ToString();
        Category? chosen = null;
        if (category.Length > 0) chosen = Json.TryParse<Category>(category, out var found) ? found : throw Inputs.Bad(Inputs.Unreadable);
        var sort = query["sort"].ToString() is { Length: > 0 } asked ? asked : "featured";
        if (!Sorts.Contains(sort)) throw Inputs.Bad(Inputs.Unreadable);
        var inStock = query["inStock"].ToString() switch
        {
            "" or "false" or "0" => false,
            "true" or "1" => true,
            _ => throw Inputs.Bad(Inputs.Unreadable),
        };
        return new(search.Length == 0 ? null : search, chosen, sort, inStock);
    }
}

/// <summary>GET /api/admin/orders</summary>
public sealed record OrderQuery(string Search, string Show, int Page)
{
    public static readonly string[] Shows = ["all", "to_send", "refunds", .. Json.AllNames<OrderStatus>()];

    public static OrderQuery Read(IQueryCollection query)
    {
        var search = query["search"].ToString().Trim();
        if (search.Length > 100) throw Inputs.Bad("That search is too long.");
        var show = query["show"].ToString() is { Length: > 0 } asked ? asked : "all";
        if (!Shows.Contains(show)) throw Inputs.Bad(Inputs.Unreadable);
        var pageText = query["page"].ToString();
        var page = 1;
        if (pageText.Length > 0 && (!int.TryParse(pageText, NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1))
            throw Inputs.Bad(Inputs.Unreadable);
        return new(search, show, page);
    }
}

/// <summary>POST /api/admin/orders/:id/status: the moves staff make by hand.</summary>
public static class MoveInput
{
    public static OrderStatus Read(JsonElement body)
    {
        var status = Inputs.Choice<OrderStatus>(new Inputs.Fields(body)["status"], Inputs.Unreadable);
        return status is OrderStatus.Packed or OrderStatus.Shipped or OrderStatus.Delivered or OrderStatus.Cancelled
            ? status
            : throw Inputs.Bad(Inputs.Unreadable);
    }
}

/// <summary>PUT /api/admin/settings. A new setting needs a check here and in settingsInput in core/schemas.ts.</summary>
public static class SettingsInput
{
    private const string DeliveryMessage = "Delivery amounts must be between ৳0 and ৳1,00,000.";

    public static ShopSettings Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        var name = Inputs.Text(fields["name"], "Shop name", 40);
        var open = Inputs.Bool(fields["open"]);
        var notice = Inputs.OptionalText(fields["notice"], "Notice", 160);
        var phone = Inputs.OptionalText(fields["phone"], "Phone number", 40);
        var email = Inputs.String(fields["email"])?.Trim() is { Length: > 0 } ? Inputs.Email(fields["email"]) : "";
        var inside = Inputs.Int(fields["insideDhakaCents"], DeliveryMessage, 0, 10_000_000);
        var outside = Inputs.Int(fields["outsideDhakaCents"], DeliveryMessage, 0, 10_000_000);
        var freeFrom = Inputs.Int(fields["freeFromCents"], DeliveryMessage, 0, 10_000_000);
        var maxQty = Inputs.Between(fields["maxQtyPerLine"], "The most of one item", 1, 99);
        var lowStock = Inputs.Between(fields["lowStockFrom"], "Low stock", 0, 1000);
        if (fields["paymentMethods"] is not { ValueKind: JsonValueKind.Array } methods) throw Inputs.Bad(Inputs.Unreadable);
        PaymentMethod[] chosen = [.. methods.EnumerateArray().Select(method => Inputs.Method(method)).Distinct()];
        if (chosen.Length == 0) throw Inputs.Bad("Keep at least one way to pay.");
        return new ShopSettings
        {
            Name = name,
            Open = open,
            Notice = notice,
            Phone = phone,
            Email = email,
            InsideDhakaCents = inside,
            OutsideDhakaCents = outside,
            FreeFromCents = freeFrom,
            MaxQtyPerLine = maxQty,
            LowStockFrom = lowStock,
            PaymentMethods = chosen,
        };
    }
}

/// <summary>PUT /api/admin/coupons</summary>
public static class CouponInput
{
    private const string SmallestOrderMessage = "The smallest order must be between ৳0 and ৳10,00,000.";

    public static Coupon Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        var code = Inputs.String(fields["code"])?.Trim().ToUpperInvariant() ?? "";
        if (!Inputs.CodePattern().IsMatch(code)) throw Inputs.Bad("A code has 3 to 20 letters and numbers.");
        var percentOff = Inputs.Between(fields["percentOff"], "The discount", 1, 100);
        var minSubtotal = Inputs.Int(fields["minSubtotalCents"], SmallestOrderMessage, 0, 100_000_000);
        return new Coupon(code, percentOff, minSubtotal);
    }
}

/// <summary>POST /api/admin/products</summary>
public static class ProductCheck
{
    public static ProductInput Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        var id = Inputs.Id(fields["id"]);
        var slug = Inputs.String(fields["slug"])?.Trim() ?? "";
        if (!Inputs.SlugPattern().IsMatch(slug)) throw Inputs.Bad("Web address can use small letters, numbers and dashes.");
        if (slug.Length > 80) throw Inputs.Bad("Web address is too long.");
        var name = Inputs.Text(fields["name"], "Name");
        var category = Inputs.Choice<Category>(fields["category"], "Choose a category.");
        var description = Inputs.Text(fields["description"], "Description", 1000);
        var details = Inputs.List(fields["details"], 10, "Add at most 10 details.", detail => Inputs.Text(detail, "Detail", 200));
        var price = Inputs.Int(fields["priceCents"], "Price must be above zero.", 1, long.MaxValue);
        if (price > 10_000_000) throw Inputs.Bad("Price must be at most ৳1,00,000.");
        var featured = Inputs.Bool(fields["featured"]);
        var active = Inputs.Bool(fields["active"]);
        string? model = null;
        if (fields["model"] is not null)
        {
            model = Inputs.String(fields["model"]) ?? "";
            if (!Inputs.ModelPattern().IsMatch(model)) throw Inputs.Bad("That 3D model address is not valid.");
        }
        if (fields["variants"] is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() == 0)
            throw Inputs.Bad("Add at least one colour.");
        if (list.GetArrayLength() > 12) throw Inputs.Bad("Add at most 12 colours.");
        var variants = list.EnumerateArray().Select(element =>
        {
            var variant = new Inputs.Fields(element);
            var variantId = Inputs.Id(variant["id"]);
            var colourName = Inputs.Text(variant["name"], "Colour name", 40);
            var colour = Inputs.String(variant["color"]) ?? "";
            if (!Inputs.ColourPattern().IsMatch(colour)) throw Inputs.Bad("Pick a colour.");
            if (variant["images"] is not { ValueKind: JsonValueKind.Array } pictures || pictures.GetArrayLength() == 0)
                throw Inputs.Bad("Add a picture for each colour.");
            if (pictures.GetArrayLength() > 8) throw Inputs.Bad("Add at most 8 pictures for each colour.");
            string[] images =
            [
                .. pictures.EnumerateArray().Select(picture =>
                    Inputs.String(picture) is { } address && Inputs.PicturePattern().IsMatch(address)
                        ? address
                        : throw Inputs.Bad("That picture address is not valid.")),
            ];
            var stock = Inputs.Int(variant["stock"], "Stock cannot be negative.", 0, long.MaxValue);
            if (stock > 100_000) throw Inputs.Bad("Stock must be at most 100,000.");
            return new VariantInput(variantId, colourName, colour, images, stock);
        }).ToArray();
        return new ProductInput(id, slug, name, category, description, details, price, featured, active, model, variants);
    }
}

/// <summary>GET /api/admin/dashboard: the last 7, 30 or 90 days.</summary>
public static class DaysInput
{
    public static int Read(IQueryCollection query) => query["days"].ToString() switch
    {
        "" or "30" => 30,
        "7" => 7,
        "90" => 90,
        _ => throw Inputs.Bad(Inputs.Unreadable),
    };
}

/// <summary>GET /api/captcha: what the robot check is for.</summary>
public static class CaptchaInput
{
    public static string Read(IQueryCollection query) =>
        query["purpose"].ToString() is var purpose && Security.Captcha.Purposes.Contains(purpose) ? purpose : throw Inputs.Bad(Inputs.Unreadable);
}

/// <summary>POST /api/account/register</summary>
public sealed record RegisterInput(string Name, string Email, string Password, string? Captcha)
{
    public static RegisterInput Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        var name = Inputs.Text(fields["name"], "Name");
        var email = Inputs.Email(fields["email"]);
        var password = Inputs.NewPassword(fields["password"]);
        if (Accounts.Passwords.TooEasy(password, email) is { } easy) throw Inputs.Bad(easy);
        return new(name, email, password, Inputs.CaptchaAnswer(fields["captcha"]));
    }
}

/// <summary>POST /api/account/sign-in. The code is asked for only when two-step sign-in is on.</summary>
public sealed record SignInInput(string Email, string Password, string? Code, string? Captcha)
{
    public static SignInInput Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        var email = Inputs.Email(fields["email"]);
        var password = Inputs.Password(fields["password"], "Enter your password.");
        var code = Inputs.String(fields["code"])?.Trim() is { Length: > 0 } ? Inputs.Code(fields["code"]) : null;
        return new(email, password, code, Inputs.CaptchaAnswer(fields["captcha"]));
    }
}

/// <summary>POST /api/account/password</summary>
public sealed record PasswordInput(string Current, string Next)
{
    public static PasswordInput Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        return new(Inputs.Password(fields["current"], "Enter your current password."), Inputs.NewPassword(fields["next"]));
    }
}

/// <summary>POST /api/admin/staff: the new member's name, email and password, and the password of whoever adds them.</summary>
public sealed record NewStaffInput(string Name, string Email, string Password, string Current)
{
    public static NewStaffInput Read(JsonElement body)
    {
        var fields = new Inputs.Fields(body);
        var name = Inputs.Text(fields["name"], "Name");
        var email = Inputs.Email(fields["email"]);
        var password = Inputs.NewPassword(fields["password"]);
        if (Accounts.Passwords.TooEasy(password, email) is { } easy) throw Inputs.Bad(easy);
        return new(name, email, password, Inputs.Password(fields["current"], "Enter your own password."));
    }
}

/// <summary>POST /api/admin/two-step/confirm and /stop</summary>
public static class CodeInput
{
    public static string Read(JsonElement body) => Inputs.Code(new Inputs.Fields(body)["code"]);
}
