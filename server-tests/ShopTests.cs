using System.Text.Json;
using System.Text.RegularExpressions;
using Cubby.Data;
using Cubby.Payments;
using Cubby.Shop;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using static Cubby.Tests.TestShop;

namespace Cubby.Tests;

/// <summary>The shop's rules, on a database in memory. A new rule needs a test here.</summary>
public sealed class ShopTests : IDisposable
{
    private readonly TestShop kit = new();
    private ShopService Shop => kit.Shop;

    public void Dispose() => kit.Dispose();

    // Prices and delivery

    [Fact]
    public void prices_a_cart_from_the_catalogue()
    {
        var quote = Shop.Quote([kit.Item("garden-teacup", "Ivory", 2)], null, "Dhaka");
        Assert.Equal(250000, quote.SubtotalCents);
        Assert.Equal("Garden teacup and saucer", quote.Lines[0].Name);
        Assert.Equal(125000, quote.Lines[0].UnitCents);
        Assert.Empty(quote.Problems);
    }

    [Fact]
    public void charges_delivery_inside_and_outside_dhaka()
    {
        CartItem[] cart = [kit.Item("garden-teacup", "Ivory")];
        Assert.Equal(7000, Shop.Quote(cart, null, "Dhaka").ShippingCents);
        Assert.Equal(7000, Shop.Quote(cart, null, null).ShippingCents);
        Assert.Equal(13000, Shop.Quote(cart, null, "Chattogram").ShippingCents);
        Assert.Equal(125000 + 13000, Shop.Quote(cart, null, "Chattogram").TotalCents);
        Assert.Equal(0, Shop.Quote([], null, "Chattogram").ShippingCents);
    }

    [Fact]
    public void delivers_free_from_the_threshold_counted_after_the_discount()
    {
        CartItem[] cart = [kit.Item("garden-teacup", "Ivory", 4)];
        Assert.Equal(0, Shop.Quote(cart, null, "Sylhet").ShippingCents);
        var discounted = Shop.Quote(cart, "BOX10", "Sylhet");
        Assert.Equal(50000, discounted.DiscountCents);
        Assert.Equal(13000, discounted.ShippingCents);
        Assert.Equal(450000 + 13000, discounted.TotalCents);
    }

    [Fact]
    public void applies_coupons_and_explains_the_ones_that_do_not_apply()
    {
        Assert.Equal("That code is not valid.", Shop.Quote([kit.Item("garden-teacup", "Ivory")], "NOPE", null).CouponMessage);
        var small = Shop.Quote([kit.Item("garden-teacup", "Ivory")], "BOX10", null);
        Assert.Equal("BOX10 needs a subtotal of ৳3,000.", small.CouponMessage);
        Assert.Equal(0, small.DiscountCents);
        Assert.Null(small.CouponCode);
        var big = Shop.Quote([kit.Item("garden-teacup", "Ivory", 3)], "BOX10", null);
        Assert.Equal("BOX10", big.CouponCode);
        Assert.Equal(37500, big.DiscountCents);
        Assert.Null(big.CouponMessage);
    }

    [Fact]
    public void rounds_a_discount_to_the_nearest_poisha()
    {
        var product = kit.Product("trail-bottle") with { PriceCents = 12345 };
        var quote = Rules.PriceCart([new CartItem(product.Variants[0].Id, 1)], [product], "TEN", new Coupon("TEN", 10, 0), null, new ShopSettings());
        Assert.Equal(1235, quote.DiscountCents);
    }

    [Fact]
    public void adds_lines_of_the_same_colour_together()
    {
        var quote = Shop.Quote([kit.Item("garden-teacup", "Ivory", 1), kit.Item("garden-teacup", "Ivory", 2)], null, null);
        Assert.Single(quote.Lines);
        Assert.Equal(3, quote.Lines[0].Qty);
    }

    [Fact]
    public void names_every_problem_that_stops_a_checkout()
    {
        string[] Problems(params CartItem[] items) => Shop.Quote(items, null, null).Problems;
        Assert.Equal(["Glide runner in Street is sold out."], Problems(kit.Item("glide-runner", "Street")));
        Assert.Equal(["Only 4 of Trail bottle in Lime left."], Problems(kit.Item("trail-bottle", "Lime", 5)));
        Assert.Equal(["You can buy up to 10 of Garden teacup and saucer in Ivory."], Problems(kit.Item("garden-teacup", "Ivory", 11)));
        Assert.Equal(["An item in your cart is no longer sold and was left out."], Problems(new CartItem(9999, 1)));
        kit.Store.SaveSettings(kit.Store.Settings() with { Open = false });
        Assert.Equal(["The shop is not taking new orders right now. Please come back later."], Problems(kit.Item("garden-teacup", "Ivory")));
    }

    [Fact]
    public void formats_money_like_the_pages()
    {
        Assert.Equal("৳6,850", Rules.FormatMoney(685000));
        Assert.Equal("৳1,00,000", Rules.FormatMoney(10_000_000));
        Assert.Equal("৳1,23,45,678", Rules.FormatMoney(1_234_567_800));
        Assert.Equal("৳70.50", Rules.FormatMoney(7050));
        Assert.Equal("৳0", Rules.FormatMoney(0));
    }

    /// <summary>The rules exist twice. This compares the prices and districts with core/config.ts.</summary>
    [Fact]
    public void matches_the_prices_and_districts_of_core()
    {
        var config = File.ReadAllText(Path.Combine(RepositoryRoot(), "core", "config.ts"));
        long Number(string name) => long.Parse(Regex.Match(config, $@"\b{name}: (\d+)").Groups[1].Value);
        var defaults = new ShopSettings();
        Assert.Equal(defaults.InsideDhakaCents, Number("insideDhakaCents"));
        Assert.Equal(defaults.OutsideDhakaCents, Number("outsideDhakaCents"));
        Assert.Equal(defaults.FreeFromCents, Number("freeFromCents"));
        Assert.Equal(defaults.MaxQtyPerLine, Number("maxQtyPerLine"));
        Assert.Equal(defaults.LowStockFrom, Number("lowStockFrom"));
        Assert.Equal(Config.PaymentWindowMinutes, Number("paymentWindowMinutes"));
        Assert.Matches($"HOME_DISTRICT = '{Rules.HomeDistrict}'", config);

        var list = Regex.Match(config, @"export const DISTRICTS = \[(.*?)\] as const;", RegexOptions.Singleline).Groups[1].Value;
        string[] districts = [.. Regex.Matches(list, """'([^']*)'|"([^"]*)" """.Trim()).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)];
        Assert.Equal(64, Rules.Districts.Length);
        Assert.Equal(Rules.Districts, districts);
    }

    // Placing orders

    [Fact]
    public void places_a_cash_order_at_once_and_holds_the_stock()
    {
        var order = Shop.PlaceOrder(Order([kit.Item("summit-watch", "Gold", 2)]), null);
        Assert.Equal("CB-1001", order.Number);
        Assert.Equal(OrderStatus.Placed, order.Status);
        Assert.Equal(PaymentStatus.Unpaid, order.PaymentStatus);
        Assert.Equal(2580000, order.TotalCents);
        Assert.Equal(new OrderLine(kit.Colour("summit-watch", "Gold").Id, "summit-watch", "Summit chronograph", "Gold", 1290000, 2), order.Lines[0]);
        Assert.Equal([OrderStatus.Placed], order.Events.Select(e => e.Status));
        Assert.Equal(6, kit.Colour("summit-watch", "Gold").Stock);
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", order.Token);
    }

    [Fact]
    public void places_one_order_for_a_doubled_request()
    {
        var input = Order([kit.Item("lounge-chair", "Mango")]);
        var first = Shop.PlaceOrder(input, null);
        var second = Shop.PlaceOrder(input, null);
        Assert.Equal(first.Token, second.Token);
        Assert.Equal(first.Number, Shop.Repeated(input.RequestKey)?.Number);
        Assert.Equal(8, kit.Colour("lounge-chair", "Mango").Stock);
    }

    [Fact]
    public void refuses_a_cart_with_problems_and_holds_nothing()
    {
        Fails(() => Shop.PlaceOrder(Order([kit.Item("silk-pouf", "Plum"), kit.Item("glide-runner", "Street")]), null), 409, "Glide runner in Street is sold out.");
        Assert.Equal(18, kit.Colour("silk-pouf", "Plum").Stock);
    }

    [Fact]
    public void refuses_a_way_to_pay_that_is_not_available()
    {
        const string message = "That way to pay is not available. Choose another.";
        Fails(() => Shop.PlaceOrder(Order([kit.Item("barn-light", "Copper")], PaymentMethod.Bkash), null), 400, message);
        using var connected = new TestShop(new() { [PaymentMethod.Bkash] = new StandIn() });
        connected.Store.SaveSettings(new ShopSettings { PaymentMethods = [PaymentMethod.CashOnDelivery] });
        Fails(() => connected.Shop.PlaceOrder(Order([connected.Item("barn-light", "Copper")], PaymentMethod.Bkash), null), 400, message);
        Assert.Equal([new MethodOption(PaymentMethod.CashOnDelivery, false)], connected.Shop.PaymentMethods());
    }

    [Fact]
    public async Task sells_the_last_ones_once_when_many_order_at_once()
    {
        var item = kit.Item("trail-bottle", "Lime");
        var tries = Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
        {
            try
            {
                Shop.PlaceOrder(Order([item]), null);
                return true;
            }
            catch (ShopException error) when (error.Status == 409)
            {
                return false;
            }
        }));
        var placed = (await Task.WhenAll(tries)).Count(worked => worked);
        Assert.Equal(4, placed);
        Assert.Equal(0, kit.Colour("trail-bottle", "Lime").Stock);
    }

    [Fact]
    public void shows_orders_without_the_request_key_the_user_id_or_payments()
    {
        var order = Shop.PlaceOrder(Order([kit.Item("aviator-glasses", "Black")]), Shopper);
        var json = Json.Write(order);
        Assert.DoesNotContain("requestKey", json);
        Assert.DoesNotContain("userId", json);
        Assert.DoesNotContain("\"payments\"", json);
        Assert.Contains("\"paymentMethod\":\"cash_on_delivery\"", json);
        Assert.Contains("\"status\":\"placed\"", json);
    }

    [Fact]
    public void lists_a_signed_in_shoppers_own_orders_only()
    {
        var mine = Shop.PlaceOrder(Order([kit.Item("potted-plant", "Clay")]), Shopper);
        Shop.PlaceOrder(Order([kit.Item("potted-plant", "Clay")]), null);
        Assert.Equal([mine.Number], Shop.MyOrders(Shopper).Select(o => o.Number));
        Fails(() => Shop.MyOrders(null), 401, "Sign in to see your orders.");
    }

    [Fact]
    public void keeps_the_names_and_prices_of_an_order_when_the_product_changes()
    {
        var order = Shop.PlaceOrder(Order([kit.Item("orbit-speaker", "Black")]), null);
        var speaker = kit.Product("orbit-speaker");
        Shop.SaveProduct(Admin, Edit(speaker) with { Name = "Orbit speaker 2", PriceCents = 999900 });
        Assert.Equal("Orbit speaker", Shop.OrderByToken(order.Token).Lines[0].Name);
        Assert.Equal(745000, Shop.OrderByToken(order.Token).Lines[0].UnitCents);
    }

    // Order states

    [Fact]
    public async Task moves_a_cash_order_to_delivered_which_marks_it_paid()
    {
        var order = Shop.PlaceOrder(Order([kit.Item("silk-pouf", "Plum")]), null);
        foreach (var status in new[] { OrderStatus.Packed, OrderStatus.Shipped, OrderStatus.Delivered }) await Shop.MoveOrder(Admin, order.Id, status);
        var delivered = Shop.OrderByToken(order.Token);
        Assert.Equal(OrderStatus.Delivered, delivered.Status);
        Assert.Equal(PaymentStatus.Paid, delivered.PaymentStatus);
        Assert.Equal([OrderStatus.Placed, OrderStatus.Packed, OrderStatus.Shipped, OrderStatus.Delivered], delivered.Events.Select(e => e.Status));
    }

    [Fact]
    public async Task refuses_moves_that_diagram_07_does_not_have()
    {
        var order = Shop.PlaceOrder(Order([kit.Item("silk-pouf", "Plum")]), null);
        await FailsAsync(() => Shop.MoveOrder(Admin, order.Id, OrderStatus.Delivered), 409, "An order that is placed cannot become delivered.");
        await Shop.MoveOrder(Admin, order.Id, OrderStatus.Packed);
        await FailsAsync(() => Shop.CancelByCustomer(order.Token), 409, "This order is already packed, so it can no longer be cancelled here.");
        await Shop.MoveOrder(Admin, order.Id, OrderStatus.Shipped);
        await FailsAsync(() => Shop.MoveOrder(Admin, order.Id, OrderStatus.Cancelled), 409, "An order that is shipped cannot become cancelled.");
    }

    [Fact]
    public async Task lets_shoppers_cancel_until_packed_and_returns_the_stock()
    {
        var order = Shop.PlaceOrder(Order([kit.Item("glass-lamp", "Umber", 2)]), null);
        Assert.Equal(10, kit.Colour("glass-lamp", "Umber").Stock);
        var cancelled = await Shop.CancelByCustomer(order.Token);
        Assert.Equal(OrderStatus.Cancelled, cancelled.Status);
        Assert.Equal(12, kit.Colour("glass-lamp", "Umber").Stock);
        await FailsAsync(() => Shop.CancelByCustomer(order.Token), 409, "This order is already cancelled, so it can no longer be cancelled here.");
        Assert.Equal(12, kit.Colour("glass-lamp", "Umber").Stock);
    }

    [Fact]
    public async Task sends_the_money_back_when_staff_cancel_a_paid_order()
    {
        var provider = new StandIn();
        using var paid = new TestShop(new() { [PaymentMethod.Bkash] = provider });
        var order = await PaidOrder(paid, provider, "summit-watch", "Red");
        var cancelled = await paid.Shop.MoveOrder(Admin, order.Id, OrderStatus.Cancelled);
        Assert.Equal(PaymentStatus.Refunded, cancelled.PaymentStatus);
        Assert.Empty(cancelled.RefundsDue);
        Assert.Equal(order.TotalCents, Assert.Single(provider.Refunds).Cents);
        Assert.Equal(5, paid.Colour("summit-watch", "Red").Stock);
    }

    [Fact]
    public async Task leaves_a_refund_the_provider_cannot_make_for_staff_to_mark()
    {
        var provider = new StandIn { RefundOutcome = RefundOutcome.Manual };
        using var paid = new TestShop(new() { [PaymentMethod.Nagad] = provider });
        var order = await PaidOrder(paid, provider, "glass-lamp", "Umber", PaymentMethod.Nagad);
        var cancelled = await paid.Shop.MoveOrder(Admin, order.Id, OrderStatus.Cancelled);
        Assert.Equal([new RefundDue(PaymentMethod.Nagad, "TX1", order.TotalCents)], cancelled.RefundsDue);
        Assert.Equal(new RefundRequest("ref-CB1001N1", "TX1", order.TotalCents), Assert.Single(provider.Refunds));
        Assert.Equal(1, paid.Shop.Dashboard(Admin, 7).RefundsDue);
        Assert.Equal(1, paid.Shop.AllOrders(Admin, new OrderQuery("", "refunds", 1)).Total);
        var marked = paid.Shop.MarkRefunded(Admin, order.Id);
        Assert.Equal(PaymentStatus.Refunded, marked.PaymentStatus);
        Assert.Empty(marked.RefundsDue);
    }

    // Payments: diagram 05, and the payments of the guide

    [Fact]
    public async Task places_the_order_when_the_pretend_provider_approves()
    {
        using var online = Online.Pretend(out _);
        Assert.Equal($"/test-payment/{online.Token}", (await online.Pay()).RedirectUrl);
        var paid = await online.Shop.FinishTestPayment(online.Token, true);
        Assert.Equal((OrderStatus.Placed, PaymentStatus.Paid, "TESTCB1001N1"), (paid.Status, paid.PaymentStatus, paid.TransactionId));
        Assert.Equal(new[] { OrderStatus.AwaitingPayment, OrderStatus.Placed }, paid.Events.Select(e => e.Status));
    }

    [Fact]
    public async Task sends_the_shopper_to_the_provider_with_the_order_and_the_way_back()
    {
        var provider = new StandIn();
        using var online = new Online(provider);
        Assert.Equal("https://pay.example/CB1001N1", (await online.Pay()).RedirectUrl);
        var start = Assert.Single(provider.Starts);
        Assert.Equal(
            new StartRequest("CB1001N1", online.Token, online.Placed.TotalCents, online.Placed.Address, "shopper@example.com", "203.0.113.7",
                $"https://shop.example/api/payments/{online.Token}/return", $"https://shop.example/api/payments/{online.Token}/cancel"),
            start);
        var attempt = Assert.Single(online.Stored.Payments);
        Assert.Equal(("ref-CB1001N1", AttemptStatus.Open, online.Placed.TotalCents), (attempt.Reference, attempt.Status, attempt.AmountCents));
    }

    [Fact]
    public async Task keeps_waiting_after_a_declined_payment_and_the_shopper_can_try_again()
    {
        using var online = Online.Pretend(out _);
        await online.Pay();
        Assert.Equal(OrderStatus.AwaitingPayment, (await online.Shop.FinishTestPayment(online.Token, false)).Status);
        await online.Pay(PaymentMethod.Nagad);
        Assert.Equal(new[] { ("CB1001N1", AttemptStatus.Failed), ("CB1001N2", AttemptStatus.Open) }, online.Stored.Payments.Select(a => (a.Id, a.Status)));
        var paid = await online.Shop.FinishTestPayment(online.Token, true);
        Assert.Equal((PaymentStatus.Paid, PaymentMethod.Nagad), (paid.PaymentStatus, paid.PaymentMethod));
    }

    [Fact]
    public async Task places_the_order_when_the_shopper_chooses_cash_instead()
    {
        using var online = Online.Pretend(out _);
        Assert.Equal(new Redirect($"/order/{online.Token}"), await online.Pay(PaymentMethod.CashOnDelivery));
        Assert.Equal((OrderStatus.Placed, PaymentMethod.CashOnDelivery, PaymentStatus.Unpaid), (online.Now().Status, online.Now().PaymentMethod, online.Now().PaymentStatus));
        Assert.Equal(new Redirect($"/order/{online.Token}"), await online.Pay());
        Assert.Empty(online.Stored.Payments);
    }

    [Fact]
    public async Task does_not_let_a_forged_return_address_decide_a_payment()
    {
        var provider = new StandIn();
        using var online = new Online(provider);
        await online.Pay();
        await online.Shop.PaymentReturned(online.Token, Query(("paymentID", "ref-someone-else"), ("status", "success")));
        Assert.Equal(new[] { ReturnHint.None }, provider.Hints);
        var returned = await online.Shop.PaymentReturned(online.Token, Query(("paymentID", "ref-CB1001N1"), ("status", "success")));
        Assert.Equal(new[] { ReturnHint.None, ReturnHint.Success }, provider.Hints);
        Assert.Equal(OrderStatus.AwaitingPayment, returned.Status);
        await online.Shop.PaymentReturned(online.Token, Query(("paymentID", "ref-CB1001N1"), ("status", "cancel")));
        await online.Shop.PaymentReturned(online.Token, Query(("payment_ref_id", "ref-CB1001N1"), ("status", "Aborted")));
        await online.Shop.PaymentReturned(online.Token, Query(("paymentID", "ref-CB1001N1")), cancelled: true);
        Assert.Equal(new[] { ReturnHint.Failed, ReturnHint.Failed, ReturnHint.Failed }, provider.Hints.Skip(2));
    }

    [Fact]
    public async Task gives_no_hint_for_an_order_that_no_longer_waits()
    {
        var provider = new StandIn();
        using var online = new Online(provider);
        await online.Pay();
        await online.Shop.CancelByCustomer(online.Token);
        await online.Shop.PaymentReturned(online.Token, Query(("paymentID", "ref-CB1001N1"), ("status", "success")));
        Assert.Equal(new[] { ReturnHint.None }, provider.Hints);
    }

    [Fact]
    public async Task waits_for_a_payment_being_confirmed_before_cancelling()
    {
        var provider = new StandIn { ConfirmTakes = TimeSpan.FromMilliseconds(100) };
        using var online = new Online(provider);
        await online.Pay();
        provider.Answer = () => PaymentResult.Paid("TX1", online.Placed.TotalCents);
        var returning = online.Shop.PaymentReturned(online.Token, Query(("paymentID", "ref-CB1001N1"), ("status", "success")));
        var cancelled = await online.Shop.CancelByCustomer(online.Token);
        await returning;
        Assert.Equal(new[] { ReturnHint.Success }, provider.Hints);
        Assert.Equal(new[] { OrderStatus.AwaitingPayment, OrderStatus.Placed, OrderStatus.Cancelled }, cancelled.Events.Select(e => e.Status));
        Assert.Equal(PaymentStatus.Refunded, cancelled.PaymentStatus);
        Assert.Single(provider.Refunds);
    }

    [Fact]
    public async Task confirms_a_payment_once_however_often_the_shopper_comes_back()
    {
        var provider = new StandIn { ConfirmTakes = TimeSpan.FromMilliseconds(50) };
        using var online = new Online(provider);
        await online.Pay();
        provider.Answer = () => PaymentResult.Paid("TX1", online.Placed.TotalCents);
        var success = Query(("paymentID", "ref-CB1001N1"), ("status", "success"));
        await Task.WhenAll(
            online.Shop.PaymentReturned(online.Token, success),
            online.Shop.PaymentReturned(online.Token, success),
            online.Shop.CheckPayment(online.Token),
            online.Shop.CheckPayment(online.Token));
        // One request asked the provider; the others waited their turn and found the payment settled.
        Assert.Single(provider.Hints);
        Assert.Equal(new[] { OrderStatus.AwaitingPayment, OrderStatus.Placed }, online.Now().Events.Select(e => e.Status));
        Assert.Empty(online.Now().RefundsDue);
        Assert.Empty(provider.Refunds);
    }

    [Fact]
    public async Task places_nothing_when_the_amount_paid_differs_and_keeps_checking()
    {
        var provider = new StandIn();
        using var online = new Online(provider);
        await online.Pay();
        provider.Answer = () => PaymentResult.Paid("TX1", 100);
        Assert.Equal(OrderStatus.AwaitingPayment, (await online.Shop.CheckPayment(online.Token)).Status);
        Assert.Equal(AttemptStatus.Open, Assert.Single(online.Stored.Payments).Status);
        await FailsAsync(() => online.Pay(), 503, "We are still checking your last payment. Please try again in a minute.");
    }

    [Fact]
    public async Task sends_back_money_that_arrives_after_a_cancel()
    {
        using var online = Online.Pretend(out var test);
        await online.Pay();
        await online.Shop.CancelByCustomer(online.Token);
        Assert.Equal(12, online.Lamps);
        test.Finish("CB1001N1", true);
        var after = await online.Shop.CheckPayment(online.Token);
        Assert.Equal((OrderStatus.Cancelled, PaymentStatus.Refunded), (after.Status, after.PaymentStatus));
        Assert.Empty(after.RefundsDue);
        Assert.Equal(12, online.Lamps);
    }

    [Fact]
    public async Task sends_back_money_that_arrives_twice()
    {
        using var online = Online.Pretend(out var test);
        await online.Pay();
        await online.Pay();
        test.Finish("CB1001N1", true);
        test.Finish("CB1001N2", true);
        var after = await online.Shop.CheckPayment(online.Token);
        Assert.Equal((OrderStatus.Placed, PaymentStatus.Paid, "TESTCB1001N1"), (after.Status, after.PaymentStatus, after.TransactionId));
        Assert.Equal(new[] { AttemptStatus.Paid, AttemptStatus.Refunded }, online.Stored.Payments.Select(a => a.Status));
    }

    [Fact]
    public async Task says_so_when_a_provider_does_not_answer_the_start_of_a_payment()
    {
        var provider = new StandIn { StartFails = true };
        using var online = new Online(provider);
        await FailsAsync(() => online.Pay(), 502, "That payment service is not answering. Try again, or choose another way to pay.");
        Assert.Equal(AttemptStatus.Failed, Assert.Single(online.Stored.Payments).Status);
        Assert.Equal(OrderStatus.AwaitingPayment, online.Now().Status);
    }

    [Fact]
    public async Task gives_up_on_a_payment_whose_start_never_finished()
    {
        var provider = new StandIn();
        using var online = new Online(provider);
        // As if the server stopped between saving the attempt and hearing from the provider.
        var order = online.Stored;
        order.Payments.Add(new PaymentAttempt
        {
            Id = "CB1001N1",
            Method = PaymentMethod.Bkash,
            AmountCents = order.TotalCents,
            Status = AttemptStatus.Open,
            CreatedAt = order.CreatedAt,
        });
        online.Kit.Store.UpdateOrder(order);
        await online.Shop.CheckPayment(online.Token);
        Assert.Equal(AttemptStatus.Open, Assert.Single(online.Stored.Payments).Status);
        online.Kit.Clock.Pass(TimeSpan.FromMinutes(3));
        await online.Shop.CheckPayment(online.Token);
        Assert.Equal(AttemptStatus.Failed, Assert.Single(online.Stored.Payments).Status);
        Assert.Empty(provider.Hints);
    }

    [Fact]
    public async Task offers_the_pretend_page_only_for_the_pretend_provider()
    {
        var provider = new StandIn();
        using var online = new Online(provider);
        await online.Pay();
        await FailsAsync(() => online.Shop.FinishTestPayment(online.Token, true), 404, "There is no test payment to finish.");
        await FailsAsync(() => Shop.FinishTestPayment("not-an-order", true), 404, "We could not find that order.");
    }

    [Fact]
    public async Task cancels_orders_still_unpaid_a_payment_window_after_the_last_try_and_returns_the_stock()
    {
        using var online = Online.Pretend(out _);
        var neverPaid = online.Shop.PlaceOrder(Order([online.Kit.Item("glass-lamp", "Umber")], PaymentMethod.Nagad), null);
        online.Kit.Clock.Pass(TimeSpan.FromMinutes(10));
        await online.Pay();
        online.Kit.Clock.Pass(TimeSpan.FromMinutes(21));
        await online.Shop.SettleUnpaid();
        Assert.Equal(OrderStatus.Cancelled, online.Shop.OrderByToken(neverPaid.Token).Status);
        Assert.Equal(OrderStatus.AwaitingPayment, online.Now().Status);
        Assert.Equal(11, online.Lamps);
        online.Kit.Clock.Pass(TimeSpan.FromMinutes(10));
        await online.Shop.SettleUnpaid();
        Assert.Equal(OrderStatus.Cancelled, online.Now().Status);
        Assert.Equal(12, online.Lamps);
    }

    [Fact]
    public async Task finds_a_payment_whose_shopper_never_came_back()
    {
        using var online = Online.Pretend(out var test);
        await online.Pay();
        test.Finish("CB1001N1", true);
        online.Kit.Clock.Pass(TimeSpan.FromMinutes(5));
        await online.Shop.SettleUnpaid();
        Assert.Equal((OrderStatus.Placed, PaymentStatus.Paid), (online.Now().Status, online.Now().PaymentStatus));
    }

    [Fact]
    public async Task waits_while_a_provider_cannot_be_asked_and_gives_up_after_a_day()
    {
        var provider = new StandIn();
        using var online = new Online(provider);
        await online.Pay();
        provider.Answer = () => throw new HttpRequestException("The provider is down");
        online.Kit.Clock.Pass(TimeSpan.FromMinutes(60));
        await online.Shop.SettleUnpaid();
        Assert.Equal(OrderStatus.AwaitingPayment, online.Now().Status);
        online.Kit.Clock.Pass(TimeSpan.FromDays(1));
        await online.Shop.SettleUnpaid();
        Assert.Equal(OrderStatus.Cancelled, online.Now().Status);
        Assert.Equal(AttemptStatus.Failed, Assert.Single(online.Stored.Payments).Status);
        Assert.Empty(online.Kit.Store.UnsettledOrders());
    }

    // Staff

    [Fact]
    public async Task lets_only_staff_into_the_admin_rules()
    {
        Fails(() => Shop.Dashboard(null, 7), 401, "Sign in first.");
        Fails(() => Shop.AllProducts(Shopper), 403, "Only shop staff can do that.");
        Fails(() => Shop.Coupons(Shopper), 403);
        Fails(() => Shop.SaveSettings(Shopper, new ShopSettings()), 403);
        Fails(() => Shop.Customers(Shopper), 403);
        await FailsAsync(() => Shop.MoveOrder(Shopper, 1, OrderStatus.Packed), 403);
    }

    [Fact]
    public void keeps_at_least_one_connected_way_to_pay()
    {
        Fails(() => Shop.SaveSettings(Admin, new ShopSettings { PaymentMethods = [PaymentMethod.Bkash, PaymentMethod.Nagad] }), 400,
            "Keep at least one way to pay that is connected.");
        Assert.Equal("Eid holiday", Shop.SaveSettings(Admin, new ShopSettings { Notice = "Eid holiday" }).Notice);
        Assert.Equal("Eid holiday", Shop.Settings().Notice);
    }

    [Fact]
    public async Task counts_coupons_used_by_orders_that_were_not_cancelled()
    {
        var kept = Shop.PlaceOrder(Order([kit.Item("glass-lamp", "Umber")], coupon: "BOX10"), null);
        Assert.Equal("BOX10", kept.CouponCode);
        var dropped = Shop.PlaceOrder(Order([kit.Item("glass-lamp", "Umber")], coupon: "BOX10"), null);
        await Shop.CancelByCustomer(dropped.Token);
        Shop.SaveCoupon(Admin, new Coupon("EID20", 20, 0));
        Assert.Equal([new CouponUse("BOX10", 10, 300000, 1), new CouponUse("EID20", 20, 0, 0)], Shop.Coupons(Admin));
        Shop.DeleteCoupon(Admin, "EID20");
        Fails(() => Shop.DeleteCoupon(Admin, "EID20"), 404, "That code no longer exists.");
    }

    [Fact]
    public void saves_products_and_refuses_clashes_and_stale_colours()
    {
        var added = Shop.SaveProduct(Admin, new ProductInput(null, "jute-basket", "Jute basket", Category.Home, "A woven basket.", [], 90000, false, true, null,
            [new VariantInput(null, "Natural", "#c8a46e", ["/products/jute-basket-natural-1.webp"], 3)]));
        Assert.True(added.Id > 0);
        Assert.True(added.Variants[0].Id > 0);
        var sofa = Edit(kit.Product("curve-sofa"));
        Fails(() => Shop.SaveProduct(Admin, sofa with { Slug = "jute-basket" }), 409, "Another product already uses that web address.");
        Fails(() => Shop.SaveProduct(Admin, sofa with { Id = 9999 }), 404, "That product no longer exists.");
        var stolen = sofa with { Variants = [.. sofa.Variants, new VariantInput(added.Variants[0].Id, "Natural", "#c8a46e", ["/products/x.webp"], 1)] };
        Fails(() => Shop.SaveProduct(Admin, stolen), 409, "A colour on this product changed. Reload and try again.");
        var fewer = Shop.SaveProduct(Admin, sofa with { Variants = sofa.Variants[..1] });
        Assert.Single(fewer.Variants);
    }

    [Fact]
    public void finds_orders_by_number_phone_name_or_product_a_page_at_a_time()
    {
        for (var n = 0; n < 26; n++) Shop.PlaceOrder(Order([kit.Item("garden-teacup", "Ivory")]), null);
        Shop.PlaceOrder(Order([kit.Item("barn-light", "Copper")], address: new Address("Karim Mia", "01811222333", "Flat 2B", "Agrabad", "Chattogram")), null);
        OrderPage Find(string search = "", string show = "all", int page = 1) => Shop.AllOrders(Admin, new OrderQuery(search, show, page));
        Assert.Equal(25, Find().Orders.Length);
        Assert.Equal(2, Find(page: 2).Orders.Length);
        Assert.Equal(27, Find().Total);
        Assert.Equal(["CB-1027"], Find("01811222333").Orders.Select(o => o.Number));
        Assert.Equal(1, Find("karim copper").Total);
        Assert.Equal(1, Find("CB-1003").Total);
        Assert.Equal(27, Find(show: "to_send").Total);
        Assert.Equal(0, Find(show: "shipped").Total);
    }

    [Fact]
    public async Task counts_real_sales_on_the_dashboard_by_days_in_bangladesh()
    {
        kit.Clock.Now = DateTimeOffset.Parse("2026-01-31T17:00:00Z");
        var lateEvening = Shop.PlaceOrder(Order([kit.Item("garden-teacup", "Ivory")]), null);
        kit.Clock.Now = DateTimeOffset.Parse("2026-01-31T19:00:00Z");
        var afterMidnight = Shop.PlaceOrder(Order([kit.Item("silk-pouf", "Plum")]), null);
        var cancelled = Shop.PlaceOrder(Order([kit.Item("trail-bottle", "Lime")]), null);
        await Shop.CancelByCustomer(cancelled.Token);
        kit.Clock.Now = DateTimeOffset.Parse("2026-02-01T10:00:00Z");

        var board = Shop.Dashboard(Admin, 7);
        Assert.Equal(["2026-01-26", "2026-01-27", "2026-01-28", "2026-01-29", "2026-01-30", "2026-01-31", "2026-02-01"], board.Days.Select(d => d.Date));
        Assert.Equal(new DaySales("2026-01-31", 1, lateEvening.TotalCents), board.Days[^2]);
        Assert.Equal(new DaySales("2026-02-01", 1, afterMidnight.TotalCents), board.Days[^1]);
        Assert.Equal(2, board.Orders);
        Assert.Equal(lateEvening.TotalCents + afterMidnight.TotalCents, board.SalesCents);
        Assert.Equal(new Totals(0, 0), board.Before);
        Assert.Equal(2, board.ToSend);
        Assert.Equal(1, board.Statuses.Single(s => s.Status == OrderStatus.Cancelled).Orders);
        Assert.Equal(2, board.Methods.Single(m => m.Method == PaymentMethod.CashOnDelivery).Orders);
        Assert.Equal(["silk-pouf", "garden-teacup"], board.BestSellers.Select(b => b.Slug));
        Assert.Equal(3, board.Latest.Length);
    }

    [Fact]
    public void lists_low_stock_lowest_first()
    {
        Assert.Equal(
            ["Glide runner Street 0", "Curve velvet sofa Pink 3", "Curve velvet sofa Champagne 4", "Trail bottle Lime 4", "Summit chronograph Red 5"],
            Shop.Dashboard(Admin, 7).LowStock.Select(row => $"{row.Product} {row.Variant} {row.Stock}"));
    }

    [Fact]
    public void lists_customers_with_and_without_accounts_newest_order_first()
    {
        kit.Db.Run($"INSERT INTO users (email, name, role, password_hash) VALUES ({"quiet@example.com"}, {"Quiet Person"}, {Role.Customer}, {"-"})");
        kit.Clock.Now = DateTimeOffset.Parse("2026-02-01T10:00:00Z");
        Shop.PlaceOrder(Order([kit.Item("silk-pouf", "Plum")], email: "other@example.com"), Shopper);
        kit.Clock.Now = DateTimeOffset.Parse("2026-02-02T10:00:00Z");
        Shop.PlaceOrder(Order([kit.Item("silk-pouf", "Plum")], email: "guest@example.com"), null);
        var customers = Shop.Customers(Admin);
        Assert.Equal(
            [("guest@example.com", false, 1), ("shopper@example.com", true, 1), ("quiet@example.com", true, 0)],
            customers.Select(c => (c.Email, c.HasAccount, c.Orders)));
        Assert.Equal("Rahim Uddin", customers[0].Name);
        Assert.Null(customers[2].Phone);
        Assert.Null(customers[2].LastOrderAt);
    }

    // Catalogue

    private static CatalogueQuery Query(string? search = null, Category? category = null, string sort = "featured", bool inStock = false) =>
        new(search, category, sort, inStock);

    [Fact]
    public void shows_featured_products_first()
    {
        Assert.Equal(
            ["curve-sofa", "glide-runner", "summit-watch", "lounge-chair", "barn-light", "glass-lamp", "potted-plant",
             "garden-teacup", "silk-pouf", "aviator-glasses", "orbit-speaker", "trail-bottle"],
            Shop.Catalogue(Query()).Select(p => p.Slug));
    }

    [Fact]
    public void searches_filters_and_sorts()
    {
        Assert.Equal(["barn-light"], Shop.Catalogue(Query("copper")).Select(p => p.Slug));
        Assert.Equal(["orbit-speaker"], Shop.Catalogue(Query("BLACK speaker")).Select(p => p.Slug));
        Assert.Equal(["barn-light", "glass-lamp"], Shop.Catalogue(Query(category: Category.Lighting)).Select(p => p.Slug));
        Assert.Equal("garden-teacup", Shop.Catalogue(Query(sort: "price-asc"))[0].Slug);
        Assert.Equal("curve-sofa", Shop.Catalogue(Query(sort: "price-desc"))[0].Slug);
        Assert.Equal("aviator-glasses", Shop.Catalogue(Query(sort: "name"))[0].Slug);
        var bottle = Edit(kit.Product("trail-bottle"));
        Shop.SaveProduct(Admin, bottle with { Variants = [.. bottle.Variants.Select(v => v with { Stock = 0 })] });
        Assert.DoesNotContain("trail-bottle", Shop.Catalogue(Query(inStock: true)).Select(p => p.Slug));
        Assert.Contains("trail-bottle", Shop.Catalogue(Query()).Select(p => p.Slug));
    }

    [Fact]
    public void hides_products_staff_took_off_sale()
    {
        Shop.SaveProduct(Admin, Edit(kit.Product("silk-pouf")) with { Active = false });
        Assert.DoesNotContain("silk-pouf", Shop.Catalogue(Query()).Select(p => p.Slug));
        Fails(() => Shop.Product("silk-pouf"), 404, "We could not find that product.");
        Assert.Contains("silk-pouf", Shop.AllProducts(Admin).Select(p => p.Slug));
    }

    [Fact]
    public void reads_the_catalogue_query_from_the_address()
    {
        var query = CatalogueQuery.Read(new QueryCollection(new Dictionary<string, StringValues>
        {
            ["search"] = " lamp ",
            ["category"] = "lighting",
            ["sort"] = "price-desc",
            ["inStock"] = "true",
        }));
        Assert.Equal(new CatalogueQuery("lamp", Category.Lighting, "price-desc", true), query);
        Assert.Equal(new CatalogueQuery(null, null, "featured", false), CatalogueQuery.Read(new QueryCollection()));
        Fails(() => CatalogueQuery.Read(new QueryCollection(new Dictionary<string, StringValues> { ["sort"] = "cheapest" })), 400);
    }

    // Input checks

    [Theory]
    [InlineData("01712345678")]
    [InlineData("01712-345678")]
    [InlineData("01712 345678")]
    [InlineData("+8801712345678")]
    [InlineData("8801712345678")]
    public void accepts_mobile_numbers_written_in_the_usual_ways(string written)
    {
        Assert.Equal("01712345678", Inputs.Phone(Parse(JsonSerializer.Serialize(written))));
    }

    [Theory]
    [InlineData("01212345678")]
    [InlineData("0171234567")]
    [InlineData("০১৭১২৩৪৫৬৭৮")]
    public void refuses_numbers_that_are_not_bangladeshi_mobiles(string written)
    {
        Fails(() => Inputs.Phone(Parse(JsonSerializer.Serialize(written))), 400, "Enter a Bangladeshi mobile number, such as 01712 345678.");
    }

    [Fact]
    public void checks_an_order_with_messages_for_shoppers()
    {
        const string good = """
            {"items":[{"variantId":1,"qty":1}],"coupon":" box10 ","email":" Shopper@Example.com ",
             "address":{"name":"Rahim","phone":"01712-345678","line1":"House 4","area":"Dhanmondi","district":"Dhaka"},
             "paymentMethod":"cash_on_delivery","requestKey":"8b4c0f53-7d29-4d8e-9a43-1c2f5e6a7b8c"}
            """;
        var input = OrderInput.Read(Parse(good));
        Assert.Equal("BOX10", input.Coupon);
        Assert.Equal("shopper@example.com", input.Email);
        Assert.Equal("01712345678", input.Address.Phone);
        Assert.Equal(PaymentMethod.CashOnDelivery, input.PaymentMethod);

        string Problem(string from, string to) => Fails(() => OrderInput.Read(Parse(good.Replace(from, to))), 400).Message;
        Assert.Equal("Your cart is empty.", Problem("""[{"variantId":1,"qty":1}]""", "[]"));
        Assert.Equal("Enter a valid email address.", Problem("Shopper@Example.com", "not-an-email"));
        Assert.Equal("Name is required.", Problem("\"Rahim\"", "\"  \""));
        Assert.Equal("Choose a district.", Problem("\"Dhaka\"", "\"Atlantis\""));
        Assert.Equal("Choose how to pay.", Problem("cash_on_delivery", "card"));
        Assert.Equal(Inputs.CartUnreadable, Problem("\"qty\":1", "\"qty\":100"));
        Assert.Null(OrderInput.Read(Parse(good.Replace("\" box10 \"", "\"\""))).Coupon);
    }

    [Fact]
    public void checks_settings_and_coupons()
    {
        var settings = Json.Write(new ShopSettings());
        Assert.Equal(new ShopSettings().PaymentMethods, SettingsInput.Read(Parse(settings)).PaymentMethods);
        Fails(() => SettingsInput.Read(Parse(settings.Replace("\"insideDhakaCents\":7000", "\"insideDhakaCents\":-1"))), 400,
            "Delivery amounts must be between ৳0 and ৳1,00,000.");
        Fails(() => SettingsInput.Read(Parse(settings.Replace("\"lowStockFrom\":5", "\"lowStockFrom\":1001"))), 400, "Low stock must be between 0 and 1,000.");
        Fails(() => SettingsInput.Read(Parse(settings.Replace("\"bkash\",\"nagad\",\"cash_on_delivery\"", ""))), 400, "Keep at least one way to pay.");
        Assert.Equal("EID20", CouponInput.Read(Parse("""{"code":"eid20","percentOff":20,"minSubtotalCents":0}""")).Code);
        Fails(() => CouponInput.Read(Parse("""{"code":"E!","percentOff":20,"minSubtotalCents":0}""")), 400, "A code has 3 to 20 letters and numbers.");
        Fails(() => CouponInput.Read(Parse("""{"code":"EID","percentOff":101,"minSubtotalCents":0}""")), 400, "The discount must be between 1 and 100.");
    }

    [Fact]
    public void accepts_every_sample_product()
    {
        foreach (var product in Setup.ReadSeed().Products)
            Assert.Equal(product.Slug, ProductCheck.Read(Parse(Json.Write(product))).Slug);
    }

    // The database

    [Fact]
    public void keeps_sql_holes_as_parameters()
    {
        const string attack = "x'); DROP TABLE orders; --";
        Shop.SaveCoupon(Admin, new Coupon(attack, 10, 0));
        Assert.Equal(attack, kit.Store.Coupon(attack)?.Code);
        Assert.Equal(0, Shop.AllOrders(Admin, new OrderQuery(attack, "all", 1)).Total);
        Shop.PlaceOrder(Order([kit.Item("garden-teacup", "Ivory")]), null);
        Assert.Single(kit.Store.Orders());
    }

    [Fact]
    public void puts_everything_back_when_a_transaction_fails()
    {
        var lamp = kit.Colour("glass-lamp", "Umber");
        Assert.Throws<InvalidOperationException>(() => kit.Store.Transaction(() =>
        {
            kit.Store.TakeStock(lamp.Id, 5);
            throw new InvalidOperationException("Something broke");
        }));
        Assert.Equal(12, kit.Colour("glass-lamp", "Umber").Stock);
        Assert.False(kit.Store.TakeStock(lamp.Id, 13));
    }

    [Fact]
    public void refuses_a_database_of_another_version()
    {
        var folder = Directory.CreateTempSubdirectory("cubby-test-");
        var path = Path.Combine(folder.FullName, "shop.db");
        try
        {
            new Database(path).Dispose();
            using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                raw.Open();
                using var command = raw.CreateCommand();
                command.CommandText = "PRAGMA user_version = 99";
                command.ExecuteNonQuery();
            }
            var error = Assert.Throws<InvalidOperationException>(() => new Database(path));
            Assert.Contains("version 99", error.Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>A stored product as staff would send it back.</summary>
    private static ProductInput Edit(Product product) => new(
        product.Id, product.Slug, product.Name, product.Category, product.Description, product.Details, product.PriceCents,
        product.Featured, product.Active, product.Model,
        [.. product.Variants.Select(v => new VariantInput(v.Id, v.Name, v.Color, v.Images, v.Stock))]);

    /// <summary>An order paid online, as if the provider had confirmed it.</summary>
    /// <summary>An order paid online: StartPayment, then the provider says paid.</summary>
    private static async Task<PublicOrder> PaidOrder(TestShop shop, StandIn provider, string slug, string colour, PaymentMethod method = PaymentMethod.Bkash)
    {
        var placed = shop.Shop.PlaceOrder(Order([shop.Item(slug, colour)], method), null);
        await shop.Shop.StartPayment(placed.Token, method, Context);
        provider.Answer = () => PaymentResult.Paid("TX1", placed.TotalCents);
        var paid = await shop.Shop.CheckPayment(placed.Token);
        Assert.Equal((OrderStatus.Placed, PaymentStatus.Paid), (paid.Status, paid.PaymentStatus));
        return paid;
    }

    private static Dictionary<string, string> Query(params (string Name, string Value)[] pairs) =>
        pairs.ToDictionary(pair => pair.Name, pair => pair.Value);

    /// <summary>A shop with the given providers, and an order of a glass lamp that waits for its payment.</summary>
    private sealed class Online : IDisposable
    {
        public Online(IPaymentProvider provider, PaymentMethod method = PaymentMethod.Bkash)
            : this(new Dictionary<PaymentMethod, IPaymentProvider> { [method] = provider }, method)
        {
        }

        private Online(Dictionary<PaymentMethod, IPaymentProvider> providers, PaymentMethod method)
        {
            Kit = new TestShop(providers);
            Placed = Kit.Shop.PlaceOrder(TestShop.Order([Kit.Item("glass-lamp", "Umber")], method), null);
        }

        /// <summary>The pretend provider, for both bKash and Nagad.</summary>
        public static Online Pretend(out TestProvider test)
        {
            test = new TestProvider();
            return new Online(new Dictionary<PaymentMethod, IPaymentProvider> { [PaymentMethod.Bkash] = test, [PaymentMethod.Nagad] = test }, PaymentMethod.Bkash);
        }

        public TestShop Kit { get; }
        public PublicOrder Placed { get; }
        public ShopService Shop => Kit.Shop;
        public string Token => Placed.Token;
        public Order Stored => Kit.Store.OrderById(Placed.Id)!;
        public long Lamps => Kit.Colour("glass-lamp", "Umber").Stock;

        public Task<Redirect> Pay(PaymentMethod method = PaymentMethod.Bkash) => Shop.StartPayment(Token, method, Context);

        public PublicOrder Now() => Shop.OrderByToken(Token);

        public void Dispose() => Kit.Dispose();
    }
}
