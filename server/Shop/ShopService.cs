using Cubby.Data;
using Cubby.Payments;

namespace Cubby.Shop;

/// <summary>
/// Every rule of the shop. Routes only read the input, call this and reply; pages only show. core/shopService.ts
/// repeats these rules for the demo: change this first, then that to match.
/// An order is read, changed and saved inside one transaction, and a payment provider is never called inside one.
/// </summary>
public sealed class ShopService(
    Store store,
    IReadOnlyDictionary<PaymentMethod, IPaymentProvider> providers,
    TimeProvider clock,
    ILogger<ShopService> log)
{
    private const int PageSize = 25;

    private DateTimeOffset Now => clock.GetUtcNow();

    private static bool InStock(Product product) => product.Variants.Any(variant => variant.Stock > 0);

    private static bool ToSend(Order order) => order.Status is OrderStatus.Placed or OrderStatus.Packed;

    private static bool OwesRefund(Order order) => order.Payments.Any(payment => payment.Status == AttemptStatus.RefundDue);

    /// <summary>Sales are orders that were not cancelled and are not waiting for payment.</summary>
    private static bool IsSale(Order order) => order.Status is not (OrderStatus.Cancelled or OrderStatus.AwaitingPayment);

    private static string Spoken(OrderStatus status) => Json.Name(status).Replace('_', ' ');

    public Product[] Catalogue(CatalogueQuery query)
    {
        var words = (query.Search ?? "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var found = store.Products().Where(product =>
        {
            var text = string.Join(' ', [product.Name, Json.Name(product.Category), product.Description, .. product.Variants.Select(v => v.Name)])
                .ToLowerInvariant();
            return product.Active
                && (query.Category is null || product.Category == query.Category)
                && (!query.InStock || InStock(product))
                && words.All(word => text.Contains(word, StringComparison.Ordinal));
        });
        return query.Sort switch
        {
            "price-asc" => [.. found.OrderBy(p => p.PriceCents)],
            "price-desc" => [.. found.OrderByDescending(p => p.PriceCents)],
            "name" => [.. found.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)],
            _ => [.. found.OrderByDescending(p => p.Featured).ThenBy(p => p.Id)],
        };
    }

    public Product Product(string slug) =>
        store.Products().FirstOrDefault(product => product.Active && product.Slug == slug)
        ?? throw new ShopException(404, "We could not find that product.");

    public Quote Quote(IEnumerable<CartItem> items, string? coupon, string? district)
    {
        var found = string.IsNullOrEmpty(coupon) ? null : store.Coupon(coupon);
        return Rules.PriceCart(items, store.Products(), coupon, found, district, store.Settings());
    }

    public ShopSettings Settings() => store.Settings();

    /// <summary>The ways to pay that are both connected and switched on in the settings.</summary>
    public MethodOption[] PaymentMethods()
    {
        var switchedOn = store.Settings().PaymentMethods;
        return [.. Connected().Where(option => switchedOn.Contains(option.Method))];
    }

    private MethodOption[] Connected() =>
    [
        .. new[] { PaymentMethod.Bkash, PaymentMethod.Nagad }
            .Where(providers.ContainsKey)
            .Select(method => new MethodOption(method, providers[method].Test)),
        new MethodOption(PaymentMethod.CashOnDelivery, false),
    ];

    /// <summary>The order an earlier request with this key placed, if there was one.</summary>
    public PublicOrder? Repeated(string requestKey) =>
        store.OrderByRequestKey(requestKey) is { } order ? PublicOrder.From(order) : null;

    /// <summary>Holds the stock first. Cash orders are placed at once; online orders wait for their payment.</summary>
    public PublicOrder PlaceOrder(OrderInput input, User? user)
    {
        if (Repeated(input.RequestKey) is { } earlier) return earlier;
        RequireMethod(input.PaymentMethod);
        return PublicOrder.From(store.Transaction(() =>
        {
            if (store.OrderByRequestKey(input.RequestKey) is { } doubled) return doubled;
            var quote = Quote(input.Items, input.Coupon, input.Address.District);
            if (quote.Problems.Length > 0) throw new ShopException(409, string.Join(' ', quote.Problems));
            foreach (var line in quote.Lines)
                if (!store.TakeStock(line.VariantId, line.Qty))
                    throw new ShopException(409, $"{line.Name} in {line.VariantName} just sold out.");
            var now = Rules.Iso(Now);
            var status = input.PaymentMethod == PaymentMethod.CashOnDelivery ? OrderStatus.Placed : OrderStatus.AwaitingPayment;
            return store.CreateOrder(new Order
            {
                Token = Rules.NewToken(),
                RequestKey = input.RequestKey,
                UserId = user?.Id,
                Email = input.Email,
                Address = input.Address,
                Lines = [.. quote.Lines.Select(l => new OrderLine(l.VariantId, l.ProductSlug, l.Name, l.VariantName, l.UnitCents, l.Qty))],
                Events = [new OrderEvent(status, now)],
                SubtotalCents = quote.SubtotalCents,
                DiscountCents = quote.DiscountCents,
                ShippingCents = quote.ShippingCents,
                TotalCents = quote.TotalCents,
                CouponCode = quote.CouponCode,
                PaymentMethod = input.PaymentMethod,
                PaymentStatus = PaymentStatus.Unpaid,
                Status = status,
                CreatedAt = now,
            });
        }));
    }

    public PublicOrder OrderByToken(string token) => PublicOrder.From(FindByToken(token));

    public PublicOrder[] MyOrders(User? user)
    {
        if (user is null) throw new ShopException(401, "Sign in to see your orders.");
        return [.. store.OrdersOf(user.Id).Select(PublicOrder.From)];
    }

    public async Task<PublicOrder> CancelByCustomer(string token)
    {
        var order = FindByToken(token);
        if (!Rules.ShopperCanCancel(order.Status))
            throw new ShopException(409, $"This order is already {Json.Name(order.Status)}, so it can no longer be cancelled here.");
        return await Cancel(order.Id, Rules.ShopperCanCancel);
    }

    public Product[] AllProducts(User? user)
    {
        RequireAdmin(user);
        return [.. store.Products()];
    }

    public Product SaveProduct(User? user, ProductInput input)
    {
        RequireAdmin(user);
        return store.Transaction(() =>
        {
            var products = store.Products();
            var existing = products.FirstOrDefault(p => p.Id == input.Id);
            if (input.Id is not null && existing is null) throw new ShopException(404, "That product no longer exists.");
            if (products.Any(p => p.Slug == input.Slug && p.Id != input.Id))
                throw new ShopException(409, "Another product already uses that web address.");
            var colours = existing?.Variants.Select(v => v.Id).ToHashSet() ?? [];
            if (input.Variants.Any(v => v.Id is long id && !colours.Contains(id)))
                throw new ShopException(409, "A colour on this product changed. Reload and try again.");
            return store.SaveProduct(input);
        });
    }

    public OrderPage AllOrders(User? user, OrderQuery query)
    {
        RequireAdmin(user);
        var words = query.Search.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var found = store.Orders().Where(order =>
        {
            var shown = query.Show switch
            {
                "all" => true,
                "to_send" => ToSend(order),
                "refunds" => OwesRefund(order),
                var status => Json.Name(order.Status) == status,
            };
            if (!shown) return false;
            var a = order.Address;
            var text = string.Join(' ',
            [
                order.Number, order.Email, a.Name, a.Phone, a.Line1, a.Area, a.District,
                .. order.Lines.Select(line => $"{line.Name} {line.VariantName}"),
                .. order.Payments.Select(payment => payment.TransactionId ?? ""),
            ]).ToLowerInvariant();
            return words.All(word => text.Contains(word, StringComparison.Ordinal));
        }).ToList();
        return new OrderPage([.. found.Skip((query.Page - 1) * PageSize).Take(PageSize).Select(PublicOrder.From)], found.Count);
    }

    public async Task<PublicOrder> MoveOrder(User? user, long id, OrderStatus status)
    {
        RequireAdmin(user);
        var order = FindById(id);
        if (!Rules.StaffMoves(order.Status).Contains(status))
            throw new ShopException(409, $"An order that is {Spoken(order.Status)} cannot become {Json.Name(status)}.");
        if (status == OrderStatus.Cancelled) return await Cancel(order.Id, _ => true);
        return PublicOrder.From(store.Transaction(() =>
        {
            var fresh = FindById(id);
            if (status == OrderStatus.Delivered && fresh.PaymentMethod == PaymentMethod.CashOnDelivery) fresh.PaymentStatus = PaymentStatus.Paid;
            ApplyStatus(fresh, status);
            return fresh;
        }));
    }

    /// <summary>Staff sent the money back themselves, as for Nagad, which has no refund call here.</summary>
    public PublicOrder MarkRefunded(User? user, long id)
    {
        RequireAdmin(user);
        return PublicOrder.From(store.Transaction(() =>
        {
            var order = FindById(id);
            foreach (var attempt in order.Payments.Where(a => a.Status == AttemptStatus.RefundDue)) SetRefunded(order, attempt);
            store.UpdateOrder(order);
            return order;
        }));
    }

    public Dashboard Dashboard(User? user, int days)
    {
        RequireAdmin(user);
        var now = Now;
        string[] dates = [.. Enumerable.Range(0, days).Select(i => Rules.BangladeshDay(now.AddDays(-(days - 1 - i))))];
        var beforeStart = Rules.BangladeshDay(now.AddDays(-(2 * days - 1)));
        var orders = store.Orders();
        string DayOf(Order order) => Rules.BangladeshDay(Rules.ParseIso(order.CreatedAt));
        var recent = orders.Where(o => string.CompareOrdinal(DayOf(o), dates[0]) >= 0).ToList();
        var sales = recent.Where(IsSale).ToList();
        var salesBefore = orders
            .Where(o => IsSale(o) && string.CompareOrdinal(DayOf(o), beforeStart) >= 0 && string.CompareOrdinal(DayOf(o), dates[0]) < 0)
            .ToList();
        static long Sum(IEnumerable<Order> list) => list.Sum(o => o.TotalCents);

        var sellers = new Dictionary<string, BestSeller>();
        var sellerOrder = new List<string>();
        foreach (var line in sales.SelectMany(o => o.Lines))
        {
            if (!sellers.TryGetValue(line.ProductSlug, out var seller)) sellerOrder.Add(line.ProductSlug);
            seller ??= new BestSeller(line.ProductSlug, line.Name, 0, 0);
            sellers[line.ProductSlug] = seller with { Qty = seller.Qty + line.Qty, SalesCents = seller.SalesCents + line.Qty * line.UnitCents };
        }
        var lowStockFrom = store.Settings().LowStockFrom;

        return new Dashboard(
            sales.Count,
            Sum(sales),
            new Totals(salesBefore.Count, Sum(salesBefore)),
            [.. dates.Select(date => sales.Where(o => DayOf(o) == date).ToList()).Select((list, i) => new DaySales(dates[i], list.Count, Sum(list)))],
            [.. Enum.GetValues<OrderStatus>().Select(status => new StatusCount(status, recent.Count(o => o.Status == status)))],
            [.. Enum.GetValues<PaymentMethod>().Select(method => sales.Where(o => o.PaymentMethod == method).ToList()).Select((list, i) => new MethodSales(Enum.GetValues<PaymentMethod>()[i], list.Count, Sum(list)))],
            [.. sellerOrder.Select(slug => sellers[slug]).OrderByDescending(s => s.Qty).ThenByDescending(s => s.SalesCents).Take(5)],
            orders.Count(ToSend),
            orders.Count(OwesRefund),
            [
                .. store.Products()
                    .Where(p => p.Active)
                    .SelectMany(p => p.Variants.Select(v => new LowStock(p.Id, p.Name, v.Name, v.Stock)))
                    .Where(row => row.Stock <= lowStockFrom)
                    .OrderBy(row => row.Stock),
            ],
            [.. recent.Take(5).Select(PublicOrder.From)]);
    }

    public ShopSettings SaveSettings(User? user, ShopSettings settings)
    {
        RequireAdmin(user);
        if (!Connected().Any(option => settings.PaymentMethods.Contains(option.Method)))
            throw new ShopException(400, "Keep at least one way to pay that is connected.");
        store.SaveSettings(settings);
        return settings;
    }

    public CouponUse[] Coupons(User? user)
    {
        RequireAdmin(user);
        var counted = store.Orders().Where(o => o.Status != OrderStatus.Cancelled).ToList();
        return [.. store.Coupons().Select(c => new CouponUse(c.Code, c.PercentOff, c.MinSubtotalCents, counted.Count(o => o.CouponCode == c.Code)))];
    }

    public void SaveCoupon(User? user, Coupon coupon)
    {
        RequireAdmin(user);
        store.SaveCoupon(coupon);
    }

    public void DeleteCoupon(User? user, string code)
    {
        RequireAdmin(user);
        if (!store.DeleteCoupon(code)) throw new ShopException(404, "That code no longer exists.");
    }

    /// <summary>Everyone who has an account or has ordered, newest order first. Guests are known by their email.</summary>
    public Customer[] Customers(User? user)
    {
        RequireAdmin(user);
        var accounts = store.CustomerAccounts();
        var ordersOf = accounts.ToDictionary(account => account.Email, _ => new List<Order>(), StringComparer.Ordinal);
        foreach (var order in store.Orders())
        {
            var email = accounts.FirstOrDefault(a => a.Id == order.UserId)?.Email ?? order.Email;
            if (!ordersOf.TryGetValue(email, out var list)) ordersOf[email] = list = [];
            list.Add(order);
        }
        return
        [
            .. ordersOf.Select(pair =>
                {
                    var (email, orders) = (pair.Key, pair.Value);
                    var account = accounts.FirstOrDefault(a => a.Email == email);
                    var sales = orders.Where(IsSale).ToList();
                    return new Customer(
                        email,
                        account?.Name ?? orders[0].Address.Name,
                        orders.FirstOrDefault()?.Address.Phone,
                        account is not null,
                        sales.Count,
                        sales.Sum(o => o.TotalCents),
                        orders.FirstOrDefault()?.CreatedAt);
                })
                .OrderByDescending(c => c.LastOrderAt ?? "", StringComparer.Ordinal)
                .ThenBy(c => c.Email, StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// Cancels an order and returns its stock. Money already paid becomes "refund due" and is sent back after
    /// the transaction, as providers are never called inside one.
    /// </summary>
    private async Task<PublicOrder> Cancel(long orderId, Func<OrderStatus, bool> stillAllowed)
    {
        var refund = store.Transaction(() =>
        {
            var order = FindById(orderId);
            if (!stillAllowed(order.Status))
                throw new ShopException(409, $"This order is already {Json.Name(order.Status)}, so it can no longer be cancelled here.");
            foreach (var attempt in order.Payments.Where(a => a.Status == AttemptStatus.Paid)) attempt.Status = AttemptStatus.RefundDue;
            ApplyStatus(order, OrderStatus.Cancelled);
            return OwesRefund(order);
        });
        if (refund) await Refund(orderId);
        return PublicOrder.From(FindById(orderId));
    }

    /// <summary>Sends back what is due. What a provider cannot send back stays "refund due" for staff.</summary>
    private async Task Refund(long orderId)
    {
        foreach (var attempt in FindById(orderId).Payments.Where(a => a.Status == AttemptStatus.RefundDue))
        {
            try
            {
                if (!providers.TryGetValue(attempt.Method, out var provider)) continue;
                var outcome = await provider.Refund(new RefundRequest(attempt.Reference, attempt.TransactionId, attempt.AmountCents));
                if (outcome != RefundOutcome.Done) continue;
                store.Transaction(() =>
                {
                    var order = FindById(orderId);
                    var fresh = order.Payments.First(a => a.Id == attempt.Id);
                    if (fresh.Status != AttemptStatus.RefundDue) return;
                    SetRefunded(order, fresh);
                    store.UpdateOrder(order);
                });
            }
            catch (Exception error)
            {
                log.LogError(error, "Refund needs a person: {Attempt}", attempt.Id);
            }
        }
    }

    private static void SetRefunded(Order order, PaymentAttempt attempt)
    {
        attempt.Status = AttemptStatus.Refunded;
        if (order.Status == OrderStatus.Cancelled) order.PaymentStatus = PaymentStatus.Refunded;
    }

    /// <summary>
    /// The only way an order's state changes. Records the event, and returns the stock on cancel.
    /// Call it inside a transaction, on an order read in that transaction.
    /// </summary>
    private void ApplyStatus(Order order, OrderStatus status)
    {
        if (!Rules.CanMove(order.Status, status))
            throw new ShopException(409, $"An order that is {Spoken(order.Status)} cannot become {Json.Name(status)}.");
        order.Status = status;
        order.Events.Add(new OrderEvent(status, Rules.Iso(Now)));
        store.UpdateOrder(order);
        if (status == OrderStatus.Cancelled)
            foreach (var line in order.Lines) store.ReturnStock(line.VariantId, line.Qty);
    }

    private Order FindById(long id) => store.OrderById(id) ?? throw new ShopException(404, "We could not find that order.");

    private Order FindByToken(string token) => store.OrderByToken(token) ?? throw new ShopException(404, "We could not find that order.");

    private void RequireMethod(PaymentMethod method)
    {
        if (!PaymentMethods().Any(option => option.Method == method))
            throw new ShopException(400, "That way to pay is not available. Choose another.");
    }

    /// <summary>Every admin rule starts here. /api/admin checks it once more before reading any input.</summary>
    private static void RequireAdmin(User? user)
    {
        if (user is null) throw new ShopException(401, "Sign in first.");
        if (user.Role != Role.Admin) throw new ShopException(403, "Only shop staff can do that.");
    }
}
