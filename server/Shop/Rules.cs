using System.Globalization;
using System.Security.Cryptography;

namespace Cubby.Shop;

/// <summary>The same for every shop.</summary>
public static class Config
{
    public const string Currency = "BDT";

    /// <summary>How long items are held for an online payment, from the last try.</summary>
    public const int PaymentWindowMinutes = 30;
}

/// <summary>
/// Prices, delivery, districts and order moves. core/pricing.ts, core/config.ts and core/orderStatus.ts repeat them
/// for the demo, and a server test compares the prices and districts of the two.
/// </summary>
public static class Rules
{
    /// <summary>Delivery inside this district costs InsideDhakaCents; everywhere else costs OutsideDhakaCents.</summary>
    public const string HomeDistrict = "Dhaka";

    /// <summary>The 64 districts of Bangladesh, as shoppers choose them at checkout.</summary>
    public static readonly string[] Districts =
    [
        "Bagerhat", "Bandarban", "Barguna", "Barishal", "Bhola", "Bogura", "Brahmanbaria", "Chandpur",
        "Chapainawabganj", "Chattogram", "Chuadanga", "Cox's Bazar", "Cumilla", "Dhaka", "Dinajpur", "Faridpur",
        "Feni", "Gaibandha", "Gazipur", "Gopalganj", "Habiganj", "Jamalpur", "Jashore", "Jhalokati",
        "Jhenaidah", "Joypurhat", "Khagrachhari", "Khulna", "Kishoreganj", "Kurigram", "Kushtia", "Lakshmipur",
        "Lalmonirhat", "Madaripur", "Magura", "Manikganj", "Meherpur", "Moulvibazar", "Munshiganj", "Mymensingh",
        "Naogaon", "Narail", "Narayanganj", "Narsingdi", "Natore", "Netrokona", "Nilphamari", "Noakhali",
        "Pabna", "Panchagarh", "Patuakhali", "Pirojpur", "Rajbari", "Rajshahi", "Rangamati", "Rangpur",
        "Satkhira", "Shariatpur", "Sherpur", "Sirajganj", "Sunamganj", "Sylhet", "Tangail", "Thakurgaon",
    ];

    /// <summary>
    /// Prices a cart from the stored catalogue, never from prices a page sends. Lines of the same colour are added
    /// together. Problems are written for shoppers and stop the checkout.
    /// </summary>
    public static Quote PriceCart(
        IEnumerable<CartItem> items,
        IReadOnlyList<Product> products,
        string? code,
        Coupon? coupon,
        string? district,
        ShopSettings settings)
    {
        var wanted = new Dictionary<long, long>();
        foreach (var item in items) wanted[item.VariantId] = wanted.GetValueOrDefault(item.VariantId) + item.Qty;

        var lines = new List<QuoteLine>();
        var problems = new List<string>();
        if (!settings.Open) problems.Add("The shop is not taking new orders right now. Please come back later.");

        foreach (var (variantId, qty) in wanted)
        {
            var product = products.FirstOrDefault(p => p.Active && p.Variants.Any(v => v.Id == variantId));
            var variant = product?.Variants.First(v => v.Id == variantId);
            if (product is null || variant is null)
            {
                problems.Add("An item in your cart is no longer sold and was left out.");
                continue;
            }
            var label = $"{product.Name} in {variant.Name}";
            if (variant.Stock == 0) problems.Add($"{label} is sold out.");
            else if (qty > variant.Stock) problems.Add($"Only {variant.Stock} of {label} left.");
            if (qty > settings.MaxQtyPerLine) problems.Add($"You can buy up to {settings.MaxQtyPerLine} of {label}.");
            lines.Add(new QuoteLine(
                variantId,
                qty,
                product.Slug,
                product.Name,
                variant.Name,
                variant.Images[0],
                product.PriceCents,
                product.PriceCents * qty,
                variant.Stock));
        }

        var subtotal = lines.Sum(line => line.LineCents);
        long discount = 0;
        string? couponCode = null;
        string? couponMessage = null;
        if (!string.IsNullOrEmpty(code))
        {
            if (coupon is null) couponMessage = "That code is not valid.";
            else if (subtotal < coupon.MinSubtotalCents)
                couponMessage = $"{coupon.Code} needs a subtotal of {FormatMoney(coupon.MinSubtotalCents)}.";
            else
            {
                discount = (long)Math.Round(subtotal * (decimal)coupon.PercentOff / 100m, MidpointRounding.AwayFromZero);
                couponCode = coupon.Code;
            }
        }

        var afterDiscount = subtotal - discount;
        var shipping = lines.Count == 0 || afterDiscount >= settings.FreeFromCents
            ? 0
            : string.IsNullOrEmpty(district) || district == HomeDistrict
                ? settings.InsideDhakaCents
                : settings.OutsideDhakaCents;

        return new Quote([.. lines], subtotal, discount, shipping, afterDiscount + shipping, couponCode, [.. problems], couponMessage);
    }

    /// <summary>Where each state may go next: the order states of diagram 07.</summary>
    public static readonly IReadOnlyDictionary<OrderStatus, OrderStatus[]> NextStatus = new Dictionary<OrderStatus, OrderStatus[]>
    {
        [OrderStatus.AwaitingPayment] = [OrderStatus.Placed, OrderStatus.Cancelled],
        [OrderStatus.Placed] = [OrderStatus.Packed, OrderStatus.Cancelled],
        [OrderStatus.Packed] = [OrderStatus.Shipped, OrderStatus.Cancelled],
        [OrderStatus.Shipped] = [OrderStatus.Delivered],
        [OrderStatus.Delivered] = [],
        [OrderStatus.Cancelled] = [],
    };

    public static bool CanMove(OrderStatus from, OrderStatus to) => NextStatus[from].Contains(to);

    /// <summary>The moves staff make by hand. A payment, or the shopper choosing cash, is what places an order.</summary>
    public static OrderStatus[] StaffMoves(OrderStatus status) => [.. NextStatus[status].Where(next => next != OrderStatus.Placed)];

    /// <summary>Shoppers may cancel until the order is packed.</summary>
    public static bool ShopperCanCancel(OrderStatus status) => status is OrderStatus.AwaitingPayment or OrderStatus.Placed;

    /// <summary>Money is kept in poisha. Format it only to show it: ৳6,850, ৳1,00,000 or ৳70.50.</summary>
    public static string FormatMoney(long cents)
    {
        var sign = cents < 0 ? "-" : "";
        var whole = Math.Abs(cents / 100).ToString(CultureInfo.InvariantCulture);
        var poisha = Math.Abs(cents % 100);
        // Indian grouping: the last three digits, then twos.
        var groups = new List<string>();
        if (whole.Length > 3)
        {
            groups.Add(whole[^3..]);
            whole = whole[..^3];
            while (whole.Length > 2)
            {
                groups.Insert(0, whole[^2..]);
                whole = whole[..^2];
            }
        }
        groups.Insert(0, whole);
        return $"{sign}৳{string.Join(',', groups)}" + (poisha == 0 ? "" : $".{poisha:00}");
    }

    /// <summary>A day in Bangladesh (UTC+6, no summer time), whatever the server's clock says.</summary>
    public static string BangladeshDay(DateTimeOffset at) =>
        at.ToOffset(TimeSpan.FromHours(6)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A time as the API and the database write it, such as 2026-01-31T18:00:00.000Z.</summary>
    public static string Iso(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static DateTimeOffset ParseIso(string iso) =>
        DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    /// <summary>A random UUID from the system's secure random source, for secrets such as an order's address.</summary>
    public static string NewToken()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        var hex = Convert.ToHexStringLower(bytes);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }
}
