namespace Cubby.Shop;

// The shapes of the shop. core/types.ts has the same shapes in TypeScript, and the API sends these as JSON
// with the same names: camelCase fields, and enums in snake_case such as "cash_on_delivery".
// Money is always a whole number of poisha, 100 to the taka, in fields ending Cents.

public enum Category { Furniture, Lighting, Home, Accessories }

/// <summary>bKash and Nagad are paid on the provider's own page. Cash on delivery is always offered besides.</summary>
public enum PaymentMethod { Bkash, Nagad, CashOnDelivery }

public enum OrderStatus { AwaitingPayment, Placed, Packed, Shipped, Delivered, Cancelled }

public enum PaymentStatus { Unpaid, Paid, Refunded }

/// <summary>Each try at paying is its own attempt, so failed and repeated payments are never lost.</summary>
public enum AttemptStatus { Open, Paid, Failed, RefundDue, Refunded }

public enum Role { Customer, Admin }

/// <summary>An expected failure, such as an empty cart. Its message is shown to shoppers, so write it for them.</summary>
public sealed class ShopException(int status, string message, string? need = null) : Exception(message)
{
    public int Status { get; } = status;

    /// <summary>"captcha" asks the page for the robot check; "code" asks for the code from the phone.</summary>
    public string? Need { get; } = need;

    /// <summary>For a 429: how long to wait, sent as Retry-After.</summary>
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>Square pictures, the plain front view first.</summary>
public sealed record Variant(long Id, string Name, string Color, string[] Images, long Stock);

public sealed record Product(
    long Id,
    string Slug,
    string Name,
    Category Category,
    string Description,
    string[] Details,
    long PriceCents,
    bool Featured,
    bool Active,
    string? Model,
    Variant[] Variants);

/// <summary>A product as staff save it: new products and new colours have no id yet.</summary>
public sealed record ProductInput(
    long? Id,
    string Slug,
    string Name,
    Category Category,
    string Description,
    string[] Details,
    long PriceCents,
    bool Featured,
    bool Active,
    string? Model,
    VariantInput[] Variants);

public sealed record VariantInput(long? Id, string Name, string Color, string[] Images, long Stock);

public sealed record CartItem(long VariantId, long Qty);

public sealed record QuoteLine(
    long VariantId,
    long Qty,
    string ProductSlug,
    string Name,
    string VariantName,
    string Image,
    long UnitCents,
    long LineCents,
    long Stock);

/// <summary>A cart priced from the stored catalogue. Problems stop the checkout and say why.</summary>
public sealed record Quote(
    QuoteLine[] Lines,
    long SubtotalCents,
    long DiscountCents,
    long ShippingCents,
    long TotalCents,
    string? CouponCode,
    string[] Problems,
    string? CouponMessage);

public sealed record Coupon(string Code, long PercentOff, long MinSubtotalCents);

public sealed record CouponUse(string Code, long PercentOff, long MinSubtotalCents, int Orders);

public sealed record Address(string Name, string Phone, string Line1, string Area, string District);

/// <summary>Name and price are copied at purchase, so later product edits never change an old order.</summary>
public sealed record OrderLine(long VariantId, string ProductSlug, string Name, string VariantName, long UnitCents, long Qty);

public sealed record OrderEvent(OrderStatus Status, string At);

public sealed class PaymentAttempt
{
    public string Id { get; set; } = "";
    public PaymentMethod Method { get; set; }
    public string? Reference { get; set; }
    public string? TransactionId { get; set; }
    public long AmountCents { get; set; }
    public AttemptStatus Status { get; set; }
    public string CreatedAt { get; set; } = "";
}

public sealed class Order
{
    public long Id { get; set; }
    public string Number { get; set; } = "";

    /// <summary>The secret in the order's address. Whoever has it can see and cancel the order.</summary>
    public string Token { get; set; } = "";

    /// <summary>Made by the shopper's browser, so a doubled request places one order. Never leaves the server.</summary>
    public string RequestKey { get; set; } = "";

    public long? UserId { get; set; }
    public string Email { get; set; } = "";
    public Address Address { get; set; } = new("", "", "", "", "");
    public List<OrderLine> Lines { get; set; } = [];
    public List<OrderEvent> Events { get; set; } = [];
    public long SubtotalCents { get; set; }
    public long DiscountCents { get; set; }
    public long ShippingCents { get; set; }
    public long TotalCents { get; set; }
    public string? CouponCode { get; set; }
    public PaymentMethod PaymentMethod { get; set; }
    public PaymentStatus PaymentStatus { get; set; }
    public List<PaymentAttempt> Payments { get; set; } = [];
    public OrderStatus Status { get; set; }
    public string CreatedAt { get; set; } = "";
}

public sealed record RefundDue(PaymentMethod Method, string? TransactionId, long AmountCents);

/// <summary>What shoppers and staff are shown of an order: no request key, user id or payment details.</summary>
public sealed record PublicOrder(
    long Id,
    string Number,
    string Token,
    string Email,
    Address Address,
    OrderLine[] Lines,
    OrderEvent[] Events,
    long SubtotalCents,
    long DiscountCents,
    long ShippingCents,
    long TotalCents,
    string? CouponCode,
    PaymentMethod PaymentMethod,
    PaymentStatus PaymentStatus,
    OrderStatus Status,
    string CreatedAt,
    string? TransactionId,
    RefundDue[] RefundsDue)
{
    public static PublicOrder From(Order order) => new(
        order.Id,
        order.Number,
        order.Token,
        order.Email,
        order.Address,
        [.. order.Lines],
        [.. order.Events],
        order.SubtotalCents,
        order.DiscountCents,
        order.ShippingCents,
        order.TotalCents,
        order.CouponCode,
        order.PaymentMethod,
        order.PaymentStatus,
        order.Status,
        order.CreatedAt,
        order.Payments.FirstOrDefault(p => p.TransactionId is not null && p.Status != AttemptStatus.RefundDue)?.TransactionId,
        [.. order.Payments.Where(p => p.Status == AttemptStatus.RefundDue).Select(p => new RefundDue(p.Method, p.TransactionId, p.AmountCents))]);
}

/// <summary>
/// Everything on the Shop settings page, kept as one JSON row. Anyone can read it at /api/shop, so it never holds
/// a secret. A new setting needs its default here and in core/config.ts.
/// </summary>
public sealed record ShopSettings
{
    public string Name { get; init; } = "Cubby";
    public bool Open { get; init; } = true;
    public string Notice { get; init; } = "";
    public string Phone { get; init; } = "";
    public string Email { get; init; } = "";
    public long InsideDhakaCents { get; init; } = 7000;
    public long OutsideDhakaCents { get; init; } = 13000;
    public long FreeFromCents { get; init; } = 500000;
    public long MaxQtyPerLine { get; init; } = 10;
    public long LowStockFrom { get; init; } = 5;
    public PaymentMethod[] PaymentMethods { get; init; } = [PaymentMethod.Bkash, PaymentMethod.Nagad, PaymentMethod.CashOnDelivery];
}

/// <summary>A way to pay. Test means the pretend provider: no money moves.</summary>
public sealed record MethodOption(PaymentMethod Method, bool Test);

/// <summary>Where the page sends the shopper next: the provider's payment page, or back to the order.</summary>
public sealed record Redirect(string RedirectUrl);

public sealed record User(long Id, string Email, string Name, Role Role);

public record Totals(int Orders, long SalesCents);

/// <summary>A day in Bangladesh, as 2026-01-31.</summary>
public sealed record DaySales(string Date, int Orders, long SalesCents);

public sealed record StatusCount(OrderStatus Status, int Orders);

public sealed record MethodSales(PaymentMethod Method, int Orders, long SalesCents);

public sealed record BestSeller(string Slug, string Name, long Qty, long SalesCents);

public sealed record LowStock(long ProductId, string Product, string Variant, long Stock);

/// <summary>Real numbers only. Sales are orders that were not cancelled and are not waiting for payment.</summary>
public sealed record Dashboard(
    int Orders,
    long SalesCents,
    Totals Before,
    DaySales[] Days,
    StatusCount[] Statuses,
    MethodSales[] Methods,
    BestSeller[] BestSellers,
    int ToSend,
    int RefundsDue,
    LowStock[] LowStock,
    PublicOrder[] Latest);

public sealed record Customer(
    string Email,
    string Name,
    string? Phone,
    bool HasAccount,
    int Orders,
    long SpentCents,
    string? LastOrderAt);

public sealed record OrderPage(PublicOrder[] Orders, int Total);
