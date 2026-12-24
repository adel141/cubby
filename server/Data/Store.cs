using Cubby.Shop;

namespace Cubby.Data;

/// <summary>
/// Products, orders, coupons and settings in the database. core/memoryStore.ts has the same methods for the demo.
/// Everything handed out is a fresh copy read from the database.
/// </summary>
public sealed class Store(Database db)
{
    /// <summary>All or nothing; see Database.Transaction. Never call a payment provider inside it.</summary>
    public T Transaction<T>(Func<T> work) => db.Transaction(work);

    public void Transaction(Action work) => db.Transaction(work);

    public List<Product> Products() => db.Transaction(() =>
    {
        var variants = db.All($"SELECT * FROM variants ORDER BY id")
            .GroupBy(row => row.Long("product_id"))
            .ToDictionary(group => group.Key, group => group.Select(ReadVariant).ToArray());
        return db.All($"SELECT * FROM products ORDER BY id")
            .Select(row => ReadProduct(row, variants.GetValueOrDefault(row.Long("id")) ?? []))
            .ToList();
    });

    /// <summary>Saves a product and its colours. Colours left out are removed; old orders keep their own copies of names.</summary>
    public Product SaveProduct(ProductInput input) => db.Transaction(() =>
    {
        var details = Json.Write(input.Details);
        long id;
        if (input.Id is long existing)
        {
            db.Run($"""
                UPDATE products SET slug = {input.Slug}, name = {input.Name}, category = {input.Category},
                  description = {input.Description}, details = {details}, price_cents = {input.PriceCents},
                  featured = {input.Featured}, active = {input.Active}, model = {input.Model}
                WHERE id = {existing}
                """);
            id = existing;
        }
        else
        {
            id = db.Insert($"""
                INSERT INTO products (slug, name, category, description, details, price_cents, featured, active, model)
                VALUES ({input.Slug}, {input.Name}, {input.Category}, {input.Description}, {details}, {input.PriceCents},
                  {input.Featured}, {input.Active}, {input.Model})
                """);
        }

        var kept = new HashSet<long>();
        foreach (var variant in input.Variants)
        {
            var images = Json.Write(variant.Images);
            if (variant.Id is long variantId)
            {
                db.Run($"""
                    UPDATE variants SET name = {variant.Name}, color = {variant.Color}, images = {images}, stock = {variant.Stock}
                    WHERE id = {variantId} AND product_id = {id}
                    """);
                kept.Add(variantId);
            }
            else
            {
                kept.Add(db.Insert($"""
                    INSERT INTO variants (product_id, name, color, images, stock)
                    VALUES ({id}, {variant.Name}, {variant.Color}, {images}, {variant.Stock})
                    """));
            }
        }
        foreach (var row in db.All($"SELECT id FROM variants WHERE product_id = {id}"))
            if (!kept.Contains(row.Long("id"))) db.Run($"DELETE FROM variants WHERE id = {row.Long("id")}");

        return Products().First(product => product.Id == id);
    });

    /// <summary>Checks and subtracts in one step: false when there is not enough.</summary>
    public bool TakeStock(long variantId, long qty) =>
        db.Run($"UPDATE variants SET stock = stock - {qty} WHERE id = {variantId} AND stock >= {qty}") == 1;

    public void ReturnStock(long variantId, long qty) =>
        db.Run($"UPDATE variants SET stock = stock + {qty} WHERE id = {variantId}");

    public Coupon? Coupon(string code) =>
        db.One($"SELECT * FROM coupons WHERE code = {code}") is { } row ? ReadCoupon(row) : null;

    public List<Coupon> Coupons() => [.. db.All($"SELECT * FROM coupons ORDER BY code").Select(ReadCoupon)];

    public void SaveCoupon(Coupon coupon) => db.Run($"""
        INSERT INTO coupons (code, percent_off, min_subtotal_cents) VALUES ({coupon.Code}, {coupon.PercentOff}, {coupon.MinSubtotalCents})
        ON CONFLICT (code) DO UPDATE SET percent_off = excluded.percent_off, min_subtotal_cents = excluded.min_subtotal_cents
        """);

    public bool DeleteCoupon(string code) => db.Run($"DELETE FROM coupons WHERE code = {code}") == 1;

    /// <summary>The settings row, or the defaults before staff first save it.</summary>
    public ShopSettings Settings() =>
        db.One($"SELECT value FROM shop_settings WHERE id = 1") is { } row ? Json.Read<ShopSettings>(row.Text("value")) : new ShopSettings();

    public void SaveSettings(ShopSettings settings)
    {
        var value = Json.Write(settings);
        db.Run($"INSERT INTO shop_settings (id, value) VALUES (1, {value}) ON CONFLICT (id) DO UPDATE SET value = excluded.value");
    }

    /// <summary>Saves a new order with its lines, events and payments, and gives it its number.</summary>
    public Order CreateOrder(Order order) => db.Transaction(() =>
    {
        var address = Json.Write(order.Address);
        var id = db.Insert($"""
            INSERT INTO orders (number, token, request_key, user_id, email, address, subtotal_cents, discount_cents,
              shipping_cents, total_cents, coupon_code, payment_method, payment_status, status, created_at)
            VALUES ({"new " + order.Token}, {order.Token}, {order.RequestKey}, {order.UserId}, {order.Email}, {address},
              {order.SubtotalCents}, {order.DiscountCents}, {order.ShippingCents}, {order.TotalCents}, {order.CouponCode},
              {order.PaymentMethod}, {order.PaymentStatus}, {order.Status}, {order.CreatedAt})
            """);
        var number = $"CB-{1000 + id}";
        db.Run($"UPDATE orders SET number = {number} WHERE id = {id}");
        foreach (var line in order.Lines)
            db.Run($"""
                INSERT INTO order_lines (order_id, variant_id, product_slug, name, variant_name, unit_cents, qty)
                VALUES ({id}, {line.VariantId}, {line.ProductSlug}, {line.Name}, {line.VariantName}, {line.UnitCents}, {line.Qty})
                """);
        foreach (var change in order.Events)
            db.Run($"INSERT INTO order_events (order_id, status, at) VALUES ({id}, {change.Status}, {change.At})");
        foreach (var payment in order.Payments) SavePayment(id, payment);
        return OrderById(id)!;
    });

    /// <summary>Saves what may change on an order: its states, its new events and its payment attempts.</summary>
    public void UpdateOrder(Order order) => db.Transaction(() =>
    {
        db.Run($"""
            UPDATE orders SET payment_method = {order.PaymentMethod}, payment_status = {order.PaymentStatus}, status = {order.Status}
            WHERE id = {order.Id}
            """);
        var saved = db.One($"SELECT COUNT(*) AS n FROM order_events WHERE order_id = {order.Id}")!.Long("n");
        foreach (var change in order.Events.Skip((int)saved))
            db.Run($"INSERT INTO order_events (order_id, status, at) VALUES ({order.Id}, {change.Status}, {change.At})");
        foreach (var payment in order.Payments) SavePayment(order.Id, payment);
    });

    /// <summary>Newest first.</summary>
    public List<Order> Orders() => db.Transaction(() => Assemble(
        db.All($"SELECT * FROM orders ORDER BY id DESC"),
        db.All($"SELECT * FROM order_lines ORDER BY id"),
        db.All($"SELECT * FROM order_events ORDER BY id"),
        db.All($"SELECT * FROM payments ORDER BY rowid")));

    /// <summary>One account's orders, newest first.</summary>
    public List<Order> OrdersOf(long userId) => db.Transaction(() => Assemble(
        db.All($"SELECT * FROM orders WHERE user_id = {userId} ORDER BY id DESC"),
        db.All($"SELECT * FROM order_lines WHERE order_id IN (SELECT id FROM orders WHERE user_id = {userId}) ORDER BY id"),
        db.All($"SELECT * FROM order_events WHERE order_id IN (SELECT id FROM orders WHERE user_id = {userId}) ORDER BY id"),
        db.All($"SELECT * FROM payments WHERE order_id IN (SELECT id FROM orders WHERE user_id = {userId}) ORDER BY rowid")));

    public Order? OrderById(long id) => db.Transaction(() => Assemble(
        db.All($"SELECT * FROM orders WHERE id = {id}"),
        db.All($"SELECT * FROM order_lines WHERE order_id = {id} ORDER BY id"),
        db.All($"SELECT * FROM order_events WHERE order_id = {id} ORDER BY id"),
        db.All($"SELECT * FROM payments WHERE order_id = {id} ORDER BY rowid")).FirstOrDefault());

    public Order? OrderByToken(string token) =>
        db.One($"SELECT id FROM orders WHERE token = {token}") is { } row ? OrderById(row.Long("id")) : null;

    public Order? OrderByRequestKey(string requestKey) =>
        db.One($"SELECT id FROM orders WHERE request_key = {requestKey}") is { } row ? OrderById(row.Long("id")) : null;

    /// <summary>Orders still waiting for money, or with a payment the provider has not answered about.</summary>
    public List<long> UnsettledOrders() =>
    [
        .. db.All($"""
            SELECT id FROM orders
            WHERE status = {OrderStatus.AwaitingPayment}
               OR id IN (SELECT order_id FROM payments WHERE status = {AttemptStatus.Open})
            ORDER BY id
            """).Select(row => row.Long("id")),
    ];

    /// <summary>Shoppers with an account, for the Customers page.</summary>
    public List<User> CustomerAccounts() =>
    [
        .. db.All($"SELECT id, email, name, role FROM users WHERE role = {Role.Customer} ORDER BY id")
            .Select(row => new User(row.Long("id"), row.Text("email"), row.Text("name"), Json.Parse<Role>(row.Text("role")))),
    ];

    private void SavePayment(long orderId, PaymentAttempt payment) => db.Run($"""
        INSERT INTO payments (id, order_id, method, reference, transaction_id, amount_cents, status, created_at)
        VALUES ({payment.Id}, {orderId}, {payment.Method}, {payment.Reference}, {payment.TransactionId}, {payment.AmountCents},
          {payment.Status}, {payment.CreatedAt})
        ON CONFLICT (id) DO UPDATE SET reference = excluded.reference, transaction_id = excluded.transaction_id,
          status = excluded.status
        """);

    private static List<Order> Assemble(List<Row> orders, List<Row> lines, List<Row> events, List<Row> payments)
    {
        var linesOf = lines.ToLookup(row => row.Long("order_id"));
        var eventsOf = events.ToLookup(row => row.Long("order_id"));
        var paymentsOf = payments.ToLookup(row => row.Long("order_id"));
        return
        [
            .. orders.Select(row =>
            {
                var id = row.Long("id");
                return new Order
                {
                    Id = id,
                    Number = row.Text("number"),
                    Token = row.Text("token"),
                    RequestKey = row.Text("request_key"),
                    UserId = row.LongOrNull("user_id"),
                    Email = row.Text("email"),
                    Address = Json.Read<Address>(row.Text("address")),
                    Lines =
                    [
                        .. linesOf[id].Select(line => new OrderLine(
                            line.Long("variant_id"),
                            line.Text("product_slug"),
                            line.Text("name"),
                            line.Text("variant_name"),
                            line.Long("unit_cents"),
                            line.Long("qty"))),
                    ],
                    Events = [.. eventsOf[id].Select(change => new OrderEvent(Json.Parse<OrderStatus>(change.Text("status")), change.Text("at")))],
                    SubtotalCents = row.Long("subtotal_cents"),
                    DiscountCents = row.Long("discount_cents"),
                    ShippingCents = row.Long("shipping_cents"),
                    TotalCents = row.Long("total_cents"),
                    CouponCode = row.TextOrNull("coupon_code"),
                    PaymentMethod = Json.Parse<PaymentMethod>(row.Text("payment_method")),
                    PaymentStatus = Json.Parse<PaymentStatus>(row.Text("payment_status")),
                    Payments =
                    [
                        .. paymentsOf[id].Select(payment => new PaymentAttempt
                        {
                            Id = payment.Text("id"),
                            Method = Json.Parse<PaymentMethod>(payment.Text("method")),
                            Reference = payment.TextOrNull("reference"),
                            TransactionId = payment.TextOrNull("transaction_id"),
                            AmountCents = payment.Long("amount_cents"),
                            Status = Json.Parse<AttemptStatus>(payment.Text("status")),
                            CreatedAt = payment.Text("created_at"),
                        }),
                    ],
                    Status = Json.Parse<OrderStatus>(row.Text("status")),
                    CreatedAt = row.Text("created_at"),
                };
            }),
        ];
    }

    private static Product ReadProduct(Row row, Variant[] variants) => new(
        row.Long("id"),
        row.Text("slug"),
        row.Text("name"),
        Json.Parse<Category>(row.Text("category")),
        row.Text("description"),
        Json.Read<string[]>(row.Text("details")),
        row.Long("price_cents"),
        row.Bool("featured"),
        row.Bool("active"),
        row.TextOrNull("model"),
        variants);

    private static Variant ReadVariant(Row row) => new(
        row.Long("id"),
        row.Text("name"),
        row.Text("color"),
        Json.Read<string[]>(row.Text("images")),
        row.Long("stock"));

    private static Coupon ReadCoupon(Row row) => new(row.Text("code"), row.Long("percent_off"), row.Long("min_subtotal_cents"));
}
