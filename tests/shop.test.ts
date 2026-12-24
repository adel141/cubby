import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { DEFAULT_SETTINGS, DISTRICTS, formatMoney } from '../core/config';
import { ShopError } from '../core/errors';
import { MemoryStore } from '../core/memoryStore';
import { HAPPY_PATH, canMove, shopperCanCancel, staffMoves } from '../core/orderStatus';
import type {
  PaymentContext,
  PaymentProvider,
  PaymentResult,
  RefundOutcome,
  RefundRequest,
  ReturnHint,
  StartRequest,
} from '../core/payments';
import { priceCart } from '../core/pricing';
import { toPublic } from '../core/publicOrder';
import {
  cartItems,
  catalogueSchema,
  couponSchema,
  orderQuerySchema,
  orderSchema,
  phone,
  productSchema,
  settingsSchema,
  type OrderInput,
} from '../core/schemas';
import { SEED_COUPONS, SEED_PRODUCTS } from '../core/seed';
import { ShopService, type Providers } from '../core/shopService';
import { TestProvider } from '../core/testProvider';
import type { CartItem, Product, ProductInput, User } from '../core/types';

const admin: User = { id: 1, email: 'admin@example.com', name: 'Shop admin', role: 'admin' };
const shopper: User = { id: 2, email: 'shopper@example.com', name: 'Rahim Uddin', role: 'customer' };
const context: PaymentContext = {
  ip: '203.0.113.9',
  urls: (token) => ({ returnUrl: `/api/payments/${token}/return`, cancelUrl: `/api/payments/${token}/return?cancelled=1` }),
};
const MINUTE = 60_000;

/** A payment provider that answers what each test tells it to, and remembers what it was asked. */
class StandIn implements PaymentProvider {
  readonly test = false;
  hints: ReturnHint[] = [];
  refunds: RefundRequest[] = [];
  answer: () => Promise<PaymentResult> = async () => ({ status: 'pending' });
  refundOutcome: RefundOutcome = 'done';
  startFails = false;

  async start({ id }: StartRequest) {
    if (this.startFails) throw new Error('No answer from the provider');
    return { reference: `ref-${id}`, redirectUrl: `https://pay.example/${id}` };
  }

  async confirm(_reference: string, hint: ReturnHint) {
    this.hints.push(hint);
    return this.answer();
  }

  async refund(request: RefundRequest) {
    this.refunds.push(request);
    return this.refundOutcome;
  }
}

function setup(providers?: Providers) {
  const store = new MemoryStore(SEED_PRODUCTS, SEED_COUPONS);
  const test = new TestProvider();
  const shop = new ShopService(store, providers ?? { bkash: test, nagad: test });
  const product = (slug: string) => store.products().find((p) => p.slug === slug)!;
  const colour = (slug: string, name: string) => product(slug).variants.find((v) => v.name === name)!;
  const item = (slug: string, name: string, qty = 1): CartItem => ({ variantId: colour(slug, name).id, qty });
  return { store, shop, test, product, colour, item };
}

const orderInput = (items: CartItem[], changes: Partial<Record<keyof OrderInput, unknown>> = {}): OrderInput =>
  orderSchema.parse({
    items,
    coupon: null,
    email: 'Shopper@Example.com',
    address: { name: 'Rahim Uddin', phone: '01712-345678', line1: 'House 4, Road 2', area: 'Dhanmondi', district: 'Dhaka' },
    paymentMethod: 'cash_on_delivery',
    requestKey: crypto.randomUUID(),
    ...changes,
  });

async function fails(work: () => unknown, status: number, message?: string) {
  try {
    await work();
  } catch (error) {
    expect(error).toBeInstanceOf(ShopError);
    expect((error as ShopError).status).toBe(status);
    if (message !== undefined) expect((error as ShopError).message).toBe(message);
    return;
  }
  throw new Error(`Expected a ${status} failure, but it worked`);
}

const quietLogs = () => vi.spyOn(console, 'error').mockImplementation(() => {});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe('money', () => {
  it('formats poisha as taka with Indian grouping', () => {
    expect(formatMoney(685000)).toBe('৳6,850');
    expect(formatMoney(10_000_000)).toBe('৳1,00,000');
    expect(formatMoney(7050)).toBe('৳70.50');
    expect(formatMoney(0)).toBe('৳0');
  });
});

describe('districts', () => {
  it('lists the 64 districts once each, Dhaka among them', () => {
    expect(DISTRICTS).toHaveLength(64);
    expect(new Set(DISTRICTS).size).toBe(64);
    expect(DISTRICTS).toContain('Dhaka');
  });
});

describe('quotes', () => {
  it('prices a cart from the catalogue and ignores prices a page sends', () => {
    const { shop, item } = setup();
    const items = cartItems.parse([{ ...item('garden-teacup', 'Ivory', 2), priceCents: 1 }]);
    expect(items[0]).not.toHaveProperty('priceCents');
    const quote = shop.quote(items, null, 'Dhaka');
    expect(quote.subtotalCents).toBe(250000);
    expect(quote.lines[0]).toMatchObject({ name: 'Garden teacup and saucer', variantName: 'Ivory', unitCents: 125000 });
    expect(quote.problems).toEqual([]);
  });

  it('charges delivery inside and outside Dhaka', () => {
    const { shop, item } = setup();
    const cart = [item('garden-teacup', 'Ivory')];
    expect(shop.quote(cart, null, 'Dhaka').shippingCents).toBe(DEFAULT_SETTINGS.insideDhakaCents);
    expect(shop.quote(cart, null, null).shippingCents).toBe(DEFAULT_SETTINGS.insideDhakaCents);
    expect(shop.quote(cart, null, 'Chattogram').shippingCents).toBe(DEFAULT_SETTINGS.outsideDhakaCents);
    expect(shop.quote(cart, null, 'Chattogram').totalCents).toBe(125000 + 13000);
    expect(shop.quote([], null, 'Chattogram').shippingCents).toBe(0);
  });

  it('delivers free from the threshold, counted after the discount', () => {
    const { shop, item } = setup();
    const cart = [item('garden-teacup', 'Ivory', 4)];
    expect(shop.quote(cart, null, 'Sylhet').shippingCents).toBe(0);
    const discounted = shop.quote(cart, 'BOX10', 'Sylhet');
    expect(discounted.discountCents).toBe(50000);
    expect(discounted.shippingCents).toBe(13000);
    expect(discounted.totalCents).toBe(450000 + 13000);
  });

  it('applies coupons and explains the ones that do not apply', () => {
    const { shop, item } = setup();
    expect(shop.quote([item('garden-teacup', 'Ivory')], 'NOPE', null).couponMessage).toBe('That code is not valid.');
    const small = shop.quote([item('garden-teacup', 'Ivory')], 'BOX10', null);
    expect(small.couponMessage).toBe('BOX10 needs a subtotal of ৳3,000.');
    expect(small.discountCents).toBe(0);
    expect(small.couponCode).toBeNull();
    const big = shop.quote([item('garden-teacup', 'Ivory', 3)], 'BOX10', null);
    expect(big).toMatchObject({ couponCode: 'BOX10', discountCents: 37500, couponMessage: null });
  });

  it('rounds a discount to the nearest poisha', () => {
    const product: Product = { ...structuredClone(setup().product('trail-bottle')), priceCents: 12345 };
    const quote = priceCart(
      [{ variantId: product.variants[0].id, qty: 1 }],
      [product],
      'TEN',
      { code: 'TEN', percentOff: 10, minSubtotalCents: 0 },
      null,
      DEFAULT_SETTINGS,
    );
    expect(quote.discountCents).toBe(1235);
  });

  it('adds lines of the same colour together', () => {
    const { shop, item } = setup();
    const quote = shop.quote([item('garden-teacup', 'Ivory', 1), item('garden-teacup', 'Ivory', 2)], null, null);
    expect(quote.lines).toHaveLength(1);
    expect(quote.lines[0].qty).toBe(3);
  });

  it('names every problem that stops a checkout', () => {
    const { shop, store, item } = setup();
    const problems = (items: CartItem[]) => shop.quote(items, null, null).problems;
    expect(problems([item('glide-runner', 'Street')])).toEqual(['Glide runner in Street is sold out.']);
    expect(problems([item('trail-bottle', 'Lime', 5)])).toEqual(['Only 4 of Trail bottle in Lime left.']);
    expect(problems([item('garden-teacup', 'Ivory', 11)])).toEqual([
      'You can buy up to 10 of Garden teacup and saucer in Ivory.',
    ]);
    expect(problems([{ variantId: 9999, qty: 1 }])).toEqual(['An item in your cart is no longer sold and was left out.']);
    store.saveSettings({ ...store.settings(), open: false });
    expect(problems([item('garden-teacup', 'Ivory')])).toEqual([
      'The shop is not taking new orders right now. Please come back later.',
    ]);
  });
});

describe('placing orders', () => {
  it('places a cash order at once, holds the stock and copies names and prices', () => {
    const { shop, colour, item } = setup();
    const order = shop.placeOrder(orderInput([item('summit-watch', 'Gold', 2)]), null);
    expect(order).toMatchObject({
      number: 'CB-1001',
      status: 'placed',
      paymentMethod: 'cash_on_delivery',
      paymentStatus: 'unpaid',
      email: 'shopper@example.com',
      totalCents: 2580000,
    });
    expect(order.address.phone).toBe('01712345678');
    expect(order.lines).toEqual([
      expect.objectContaining({ name: 'Summit chronograph', variantName: 'Gold', unitCents: 1290000, qty: 2 }),
    ]);
    expect(order.events.map((e) => e.status)).toEqual(['placed']);
    expect(colour('summit-watch', 'Gold').stock).toBe(6);
  });

  it('keeps an online order waiting for its payment', () => {
    const { shop, item } = setup();
    const order = shop.placeOrder(orderInput([item('barn-light', 'Copper')], { paymentMethod: 'bkash' }), null);
    expect(order.status).toBe('awaiting_payment');
    expect(order.paymentMethod).toBe('bkash');
  });

  it('places one order for a doubled request', () => {
    const { shop, colour, item } = setup();
    const input = orderInput([item('lounge-chair', 'Mango')]);
    const first = shop.placeOrder(input, null);
    const second = shop.placeOrder(input, null);
    expect(second.token).toBe(first.token);
    expect(shop.repeated(input.requestKey)?.number).toBe(first.number);
    expect(colour('lounge-chair', 'Mango').stock).toBe(8);
  });

  it('refuses a cart with problems and holds nothing', async () => {
    const { shop, colour, item } = setup();
    await fails(
      () => shop.placeOrder(orderInput([item('silk-pouf', 'Plum'), item('glide-runner', 'Street')]), null),
      409,
      'Glide runner in Street is sold out.',
    );
    expect(colour('silk-pouf', 'Plum').stock).toBe(18);
  });

  it('refuses a way to pay that is switched off or not connected', async () => {
    const { shop, store, item } = setup();
    store.saveSettings({ ...store.settings(), paymentMethods: ['cash_on_delivery'] });
    const message = 'That way to pay is not available. Choose another.';
    await fails(() => shop.placeOrder(orderInput([item('barn-light', 'Copper')], { paymentMethod: 'bkash' }), null), 400, message);
    const offline = setup({});
    await fails(
      () => offline.shop.placeOrder(orderInput([offline.item('barn-light', 'Copper')], { paymentMethod: 'nagad' }), null),
      400,
      message,
    );
    expect(offline.shop.paymentMethods()).toEqual([{ method: 'cash_on_delivery', test: false }]);
  });

  it('shows orders without the request key, the user id or the payment attempts', () => {
    const { shop, store, item } = setup();
    const placed = shop.placeOrder(orderInput([item('aviator-glasses', 'Black')]), shopper);
    for (const field of ['requestKey', 'userId', 'payments']) expect(placed).not.toHaveProperty(field);
    expect(toPublic(store.orderById(placed.id)!)).toEqual(placed);
  });

  it("lists a signed-in shopper's own orders only", async () => {
    const { shop, item } = setup();
    const mine = shop.placeOrder(orderInput([item('potted-plant', 'Clay')]), shopper);
    shop.placeOrder(orderInput([item('potted-plant', 'Clay')]), null);
    expect(shop.myOrders(shopper).map((o) => o.number)).toEqual([mine.number]);
    await fails(() => shop.myOrders(null), 401, 'Sign in to see your orders.');
  });

  it('keeps the names and prices of an order when the product changes later', () => {
    const { shop, product, item } = setup();
    const order = shop.placeOrder(orderInput([item('orbit-speaker', 'Black')]), null);
    const speaker = product('orbit-speaker');
    shop.saveProduct(admin, { ...speaker, name: 'Orbit speaker 2', priceCents: 999900 });
    expect(shop.orderByToken(order.token).lines[0]).toMatchObject({ name: 'Orbit speaker', unitCents: 745000 });
  });
});

describe('payments', () => {
  const placeOnline = (method: 'bkash' | 'nagad' = 'bkash', providers?: Providers) => {
    const kit = setup(providers);
    const order = kit.shop.placeOrder(orderInput([kit.item('glass-lamp', 'Umber')], { paymentMethod: method }), null);
    return { ...kit, order };
  };

  it('places the order when the pretend provider approves', async () => {
    const { shop, order } = placeOnline();
    const { redirectUrl } = await shop.startPayment(order.token, 'bkash', context);
    expect(redirectUrl).toBe(`/test-payment/${order.token}`);
    const paid = await shop.finishTestPayment(order.token, true);
    expect(paid).toMatchObject({ status: 'placed', paymentStatus: 'paid', transactionId: 'TESTCB1001N1' });
    expect(paid.events.map((e) => e.status)).toEqual(['awaiting_payment', 'placed']);
  });

  it('keeps waiting after a declined payment, and the shopper can try again', async () => {
    const { shop, store, order } = placeOnline();
    await shop.startPayment(order.token, 'bkash', context);
    expect((await shop.finishTestPayment(order.token, false)).status).toBe('awaiting_payment');
    await shop.startPayment(order.token, 'nagad', context);
    expect(store.orderById(order.id)!.payments.map((a) => [a.id, a.status])).toEqual([
      ['CB1001N1', 'failed'],
      ['CB1001N2', 'open'],
    ]);
    expect((await shop.finishTestPayment(order.token, true)).paymentStatus).toBe('paid');
  });

  it('places the order when the shopper chooses cash instead', async () => {
    const { shop, order } = placeOnline();
    expect(await shop.startPayment(order.token, 'cash_on_delivery', context)).toEqual({ redirectUrl: `/order/${order.token}` });
    expect(shop.orderByToken(order.token)).toMatchObject({ status: 'placed', paymentMethod: 'cash_on_delivery' });
  });

  it('does not let a forged return address decide a payment', async () => {
    const provider = new StandIn();
    const { shop, order } = placeOnline('bkash', { bkash: provider });
    await shop.startPayment(order.token, 'bkash', context);
    await shop.paymentReturned(order.token, { paymentID: 'ref-someone-else', status: 'success' });
    expect(provider.hints).toEqual([null]);
    const returned = await shop.paymentReturned(order.token, { paymentID: 'ref-CB1001N1', status: 'success' });
    expect(provider.hints).toEqual([null, 'success']);
    expect(returned.status).toBe('awaiting_payment');
    await shop.paymentReturned(order.token, { paymentID: 'ref-CB1001N1', status: 'cancel' });
    await shop.paymentReturned(order.token, { paymentID: 'ref-CB1001N1' }, true);
    expect(provider.hints.slice(2)).toEqual(['failed', 'failed']);
  });

  it('gives no hint for an order that no longer waits', async () => {
    const provider = new StandIn();
    const { shop, order } = placeOnline('bkash', { bkash: provider });
    await shop.startPayment(order.token, 'bkash', context);
    await shop.cancelByCustomer(order.token);
    await shop.paymentReturned(order.token, { paymentID: 'ref-CB1001N1', status: 'success' });
    expect(provider.hints).toEqual([null]);
  });

  it('places nothing when the amount paid differs, and keeps checking', async () => {
    quietLogs();
    const provider = new StandIn();
    const { shop, order } = placeOnline('bkash', { bkash: provider });
    await shop.startPayment(order.token, 'bkash', context);
    provider.answer = async () => ({ status: 'paid', transactionId: 'TX1', cents: 100 });
    expect((await shop.checkPayment(order.token)).status).toBe('awaiting_payment');
    await fails(
      () => shop.startPayment(order.token, 'bkash', context),
      503,
      'We are still checking your last payment. Please try again in a minute.',
    );
  });

  it('confirms a payment once, however often the shopper comes back', async () => {
    const { shop, test, order } = placeOnline();
    await shop.startPayment(order.token, 'bkash', context);
    test.finish('CB1001N1', true);
    await Promise.all([shop.checkPayment(order.token), shop.checkPayment(order.token), shop.checkPayment(order.token)]);
    const after = shop.orderByToken(order.token);
    expect(after.events.map((e) => e.status)).toEqual(['awaiting_payment', 'placed']);
    expect(after.refundsDue).toEqual([]);
  });

  it('sends back money that arrives after a cancel', async () => {
    const { shop, test, order, colour } = placeOnline();
    await shop.startPayment(order.token, 'bkash', context);
    await shop.cancelByCustomer(order.token);
    expect(colour('glass-lamp', 'Umber').stock).toBe(12);
    test.finish('CB1001N1', true);
    const after = await shop.checkPayment(order.token);
    expect(after).toMatchObject({ status: 'cancelled', paymentStatus: 'refunded', refundsDue: [] });
  });

  it('sends back money that arrives twice', async () => {
    const { shop, test, store, order } = placeOnline();
    await shop.startPayment(order.token, 'bkash', context);
    await shop.startPayment(order.token, 'bkash', context);
    test.finish('CB1001N1', true);
    test.finish('CB1001N2', true);
    const after = await shop.checkPayment(order.token);
    expect(after).toMatchObject({ status: 'placed', paymentStatus: 'paid', transactionId: 'TESTCB1001N1' });
    expect(store.orderById(order.id)!.payments.map((a) => a.status)).toEqual(['paid', 'refunded']);
  });

  it('leaves a refund the provider cannot make for staff to mark', async () => {
    const provider = new StandIn();
    provider.refundOutcome = 'manual';
    const { shop, order } = placeOnline('nagad', { nagad: provider });
    await shop.startPayment(order.token, 'nagad', context);
    provider.answer = async () => ({ status: 'paid', transactionId: 'NG77', cents: order.totalCents });
    await shop.checkPayment(order.token);
    const cancelled = await shop.moveOrder(admin, order.id, 'cancelled');
    expect(cancelled.refundsDue).toEqual([{ method: 'nagad', transactionId: 'NG77', amountCents: order.totalCents }]);
    expect(provider.refunds).toEqual([{ reference: 'ref-CB1001N1', transactionId: 'NG77', cents: order.totalCents }]);
    expect(shop.dashboard(admin, 7).refundsDue).toBe(1);
    expect(shop.allOrders(admin, orderQuerySchema.parse({ show: 'refunds' })).total).toBe(1);
    const marked = shop.markRefunded(admin, order.id);
    expect(marked).toMatchObject({ paymentStatus: 'refunded', refundsDue: [] });
  });

  it('says so when a provider does not answer the start of a payment', async () => {
    quietLogs();
    const provider = new StandIn();
    provider.startFails = true;
    const { shop, store, order } = placeOnline('bkash', { bkash: provider });
    await fails(
      () => shop.startPayment(order.token, 'bkash', context),
      502,
      'That payment service is not answering. Try again, or choose another way to pay.',
    );
    expect(store.orderById(order.id)!.payments[0].status).toBe('failed');
  });

  it('offers the pretend page only for the pretend provider', async () => {
    const provider = new StandIn();
    const { shop, order } = placeOnline('bkash', { bkash: provider });
    await shop.startPayment(order.token, 'bkash', context);
    await fails(() => shop.finishTestPayment(order.token, true), 404, 'There is no test payment to finish.');
  });

  describe('unpaid orders', () => {
    beforeEach(() => {
      vi.useFakeTimers();
      vi.setSystemTime(new Date('2026-03-01T06:00:00Z'));
    });
    const later = (minutes: number) => vi.setSystemTime(Date.now() + minutes * MINUTE);

    it('cancels an order still unpaid a payment window after the last try, and returns the stock', async () => {
      const { shop, order, colour } = placeOnline();
      await shop.startPayment(order.token, 'bkash', context);
      later(29);
      await shop.settleUnpaid();
      expect(shop.orderByToken(order.token).status).toBe('awaiting_payment');
      expect(colour('glass-lamp', 'Umber').stock).toBe(11);
      later(2);
      await shop.settleUnpaid();
      expect(shop.orderByToken(order.token).status).toBe('cancelled');
      expect(colour('glass-lamp', 'Umber').stock).toBe(12);
    });

    it('finds a payment whose shopper never came back', async () => {
      const { shop, test, order } = placeOnline();
      await shop.startPayment(order.token, 'bkash', context);
      test.finish('CB1001N1', true);
      later(5);
      await shop.settleUnpaid();
      expect(shop.orderByToken(order.token).status).toBe('placed');
    });

    it('waits while a provider cannot be asked, and gives up after a day', async () => {
      quietLogs();
      const provider = new StandIn();
      const { shop, store, order } = placeOnline('bkash', { bkash: provider });
      await shop.startPayment(order.token, 'bkash', context);
      provider.answer = async () => {
        throw new Error('Provider is down');
      };
      later(60);
      await shop.settleUnpaid();
      expect(shop.orderByToken(order.token).status).toBe('awaiting_payment');
      later(24 * 60);
      await shop.settleUnpaid();
      expect(shop.orderByToken(order.token).status).toBe('cancelled');
      expect(store.orderById(order.id)!.payments[0].status).toBe('failed');
    });
  });
});

describe('order states', () => {
  it('follows diagram 07', () => {
    expect(canMove('awaiting_payment', 'placed')).toBe(true);
    expect(canMove('shipped', 'cancelled')).toBe(false);
    expect(canMove('delivered', 'placed')).toBe(false);
    expect(staffMoves('awaiting_payment')).toEqual(['cancelled']);
    expect(staffMoves('placed')).toEqual(['packed', 'cancelled']);
    expect(shopperCanCancel('placed')).toBe(true);
    expect(shopperCanCancel('packed')).toBe(false);
    expect(HAPPY_PATH).toEqual(['placed', 'packed', 'shipped', 'delivered']);
  });

  it('moves a cash order to delivered, which marks it paid', async () => {
    const { shop, item } = setup();
    const order = shop.placeOrder(orderInput([item('silk-pouf', 'Plum')]), null);
    for (const status of ['packed', 'shipped', 'delivered'] as const) await shop.moveOrder(admin, order.id, status);
    const delivered = shop.orderByToken(order.token);
    expect(delivered).toMatchObject({ status: 'delivered', paymentStatus: 'paid' });
    expect(delivered.events.map((e) => e.status)).toEqual(HAPPY_PATH);
  });

  it('refuses moves that diagram 07 does not have', async () => {
    const { shop, item } = setup();
    const waiting = shop.placeOrder(orderInput([item('silk-pouf', 'Plum')], { paymentMethod: 'bkash' }), null);
    await fails(() => shop.moveOrder(admin, waiting.id, 'packed'), 409, 'An order that is awaiting payment cannot become packed.');
    const placed = shop.placeOrder(orderInput([item('silk-pouf', 'Plum')]), null);
    await shop.moveOrder(admin, placed.id, 'packed');
    await fails(() => shop.cancelByCustomer(placed.token), 409, 'This order is already packed, so it can no longer be cancelled here.');
  });

  it('returns the stock and sends the money back when staff cancel a paid order', async () => {
    const { shop, colour, item } = setup();
    const order = shop.placeOrder(orderInput([item('summit-watch', 'Red', 2)], { paymentMethod: 'bkash' }), null);
    await shop.startPayment(order.token, 'bkash', context);
    await shop.finishTestPayment(order.token, true);
    await shop.moveOrder(admin, order.id, 'packed');
    const cancelled = await shop.moveOrder(admin, order.id, 'cancelled');
    expect(cancelled).toMatchObject({ status: 'cancelled', paymentStatus: 'refunded' });
    expect(colour('summit-watch', 'Red').stock).toBe(5);
  });
});

describe('staff', () => {
  it('lets only staff into the admin rules', async () => {
    const { shop } = setup();
    await fails(() => shop.dashboard(null, 7), 401, 'Sign in first.');
    await fails(() => shop.allProducts(shopper), 403, 'Only shop staff can do that.');
    await fails(() => shop.coupons(shopper), 403);
    await fails(() => shop.saveSettings(shopper, DEFAULT_SETTINGS), 403);
  });

  it('keeps at least one connected way to pay', async () => {
    const { shop } = setup({});
    await fails(
      () => shop.saveSettings(admin, { ...DEFAULT_SETTINGS, paymentMethods: ['bkash', 'nagad'] }),
      400,
      'Keep at least one way to pay that is connected.',
    );
    expect(shop.saveSettings(admin, { ...DEFAULT_SETTINGS, notice: 'Eid holiday' }).notice).toBe('Eid holiday');
    expect(shop.settings().notice).toBe('Eid holiday');
  });

  it('counts coupon use by orders that were not cancelled', async () => {
    const { shop, item } = setup();
    const kept = shop.placeOrder(orderInput([item('glass-lamp', 'Umber')], { coupon: 'box10' }), null);
    expect(kept.couponCode).toBe('BOX10');
    const dropped = shop.placeOrder(orderInput([item('glass-lamp', 'Umber')], { coupon: 'BOX10' }), null);
    await shop.cancelByCustomer(dropped.token);
    shop.saveCoupon(admin, { code: 'EID20', percentOff: 20, minSubtotalCents: 0 });
    expect(shop.coupons(admin)).toEqual([
      { code: 'BOX10', percentOff: 10, minSubtotalCents: 300000, orders: 1 },
      { code: 'EID20', percentOff: 20, minSubtotalCents: 0, orders: 0 },
    ]);
    shop.deleteCoupon(admin, 'EID20');
    await fails(() => shop.deleteCoupon(admin, 'EID20'), 404, 'That code no longer exists.');
  });

  it('saves products and refuses clashes and stale colours', async () => {
    const { shop, product } = setup();
    const added = shop.saveProduct(admin, {
      ...productSchema.parse({
        slug: 'jute-basket',
        name: 'Jute basket',
        category: 'home',
        description: 'A woven basket.',
        details: [],
        priceCents: 90000,
        featured: false,
        active: true,
        variants: [{ name: 'Natural', color: '#c8a46e', images: ['/products/jute-basket-natural-1.webp'], stock: 3 }],
      }),
    });
    expect(added.id).toBeGreaterThan(0);
    expect(added.variants[0].id).toBeGreaterThan(0);
    expect(added.model).toBeNull();
    const sofa = product('curve-sofa');
    await fails(() => shop.saveProduct(admin, { ...sofa, slug: 'jute-basket' }), 409, 'Another product already uses that web address.');
    await fails(() => shop.saveProduct(admin, { ...sofa, id: 9999 }), 404, 'That product no longer exists.');
    const stolen: ProductInput = { ...sofa, variants: [...sofa.variants, { ...added.variants[0] }] };
    await fails(() => shop.saveProduct(admin, stolen), 409, 'A colour on this product changed. Reload and try again.');
  });

  it('finds orders by number, phone, name or product, a page at a time', () => {
    const { shop, item } = setup();
    for (let n = 0; n < 26; n++) shop.placeOrder(orderInput([item('garden-teacup', 'Ivory')]), null);
    shop.placeOrder(
      orderInput([item('barn-light', 'Copper')], {
        address: { name: 'Karim Mia', phone: '01811 222333', line1: 'Flat 2B', area: 'Agrabad', district: 'Chattogram' },
      }),
      null,
    );
    const find = (query: object) => shop.allOrders(admin, orderQuerySchema.parse(query));
    expect(find({}).orders).toHaveLength(25);
    expect(find({ page: 2 }).orders).toHaveLength(2);
    expect(find({}).total).toBe(27);
    expect(find({ search: '01811222333' }).orders.map((o) => o.number)).toEqual(['CB-1027']);
    expect(find({ search: 'karim copper' }).total).toBe(1);
    expect(find({ search: 'CB-1003' }).total).toBe(1);
    expect(find({ show: 'to_send' }).total).toBe(27);
    expect(find({ show: 'shipped' }).total).toBe(0);
  });

  it('counts real sales on the dashboard, by days in Bangladesh', async () => {
    vi.useFakeTimers();
    const { shop, item } = setup();
    const at = (iso: string) => vi.setSystemTime(new Date(iso));
    at('2026-01-31T17:00:00Z');
    const lateEvening = shop.placeOrder(orderInput([item('garden-teacup', 'Ivory')]), null);
    at('2026-01-31T19:00:00Z');
    const afterMidnight = shop.placeOrder(orderInput([item('silk-pouf', 'Plum')]), null);
    shop.placeOrder(orderInput([item('barn-light', 'Copper')], { paymentMethod: 'bkash' }), null);
    const cancelled = shop.placeOrder(orderInput([item('trail-bottle', 'Lime')]), null);
    await shop.cancelByCustomer(cancelled.token);
    at('2026-02-01T10:00:00Z');
    const board = shop.dashboard(admin, 7);
    expect(board.days.map((d) => d.date)).toEqual([
      '2026-01-26',
      '2026-01-27',
      '2026-01-28',
      '2026-01-29',
      '2026-01-30',
      '2026-01-31',
      '2026-02-01',
    ]);
    expect(board.days.at(-2)).toEqual({ date: '2026-01-31', orders: 1, salesCents: lateEvening.totalCents });
    expect(board.days.at(-1)).toEqual({ date: '2026-02-01', orders: 1, salesCents: afterMidnight.totalCents });
    expect(board).toMatchObject({ orders: 2, salesCents: lateEvening.totalCents + afterMidnight.totalCents, toSend: 2 });
    expect(board.before).toEqual({ orders: 0, salesCents: 0 });
    expect(board.statuses.find((s) => s.status === 'awaiting_payment')?.orders).toBe(1);
    expect(board.statuses.find((s) => s.status === 'cancelled')?.orders).toBe(1);
    expect(board.methods.find((m) => m.method === 'cash_on_delivery')?.orders).toBe(2);
    // One of each sold, so the higher sales come first.
    expect(board.bestSellers.map((b) => b.slug)).toEqual(['silk-pouf', 'garden-teacup']);
    expect(board.latest).toHaveLength(4);
  });

  it('lists low stock, lowest first', () => {
    const { shop } = setup();
    expect(shop.dashboard(admin, 7).lowStock.map((row) => `${row.product} ${row.variant} ${row.stock}`)).toEqual([
      'Glide runner Street 0',
      'Curve velvet sofa Pink 3',
      'Curve velvet sofa Champagne 4',
      'Trail bottle Lime 4',
      'Summit chronograph Red 5',
    ]);
  });

  it('lists customers with and without accounts, newest order first', () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-02-01T10:00:00Z'));
    const { shop, item } = setup();
    shop.placeOrder(orderInput([item('silk-pouf', 'Plum')], { email: 'other@example.com' }), shopper);
    vi.setSystemTime(new Date('2026-02-02T10:00:00Z'));
    shop.placeOrder(orderInput([item('silk-pouf', 'Plum')], { email: 'guest@example.com' }), null);
    const quiet: User = { id: 3, email: 'quiet@example.com', name: 'Quiet Person', role: 'customer' };
    const customers = shop.customers(admin, [shopper, quiet]);
    expect(customers.map((c) => [c.email, c.hasAccount, c.orders])).toEqual([
      ['guest@example.com', false, 1],
      ['shopper@example.com', true, 1],
      ['quiet@example.com', true, 0],
    ]);
    expect(customers[0].name).toBe('Rahim Uddin');
    expect(customers[2]).toMatchObject({ phone: null, lastOrderAt: null, spentCents: 0 });
  });
});

describe('catalogue', () => {
  const list = (shop: ShopService, query: object) => shop.catalogue(catalogueSchema.parse(query)).map((p) => p.slug);

  it('shows featured products first', () => {
    const { shop } = setup();
    expect(list(shop, {})).toEqual([
      'curve-sofa',
      'glide-runner',
      'summit-watch',
      'lounge-chair',
      'barn-light',
      'glass-lamp',
      'potted-plant',
      'garden-teacup',
      'silk-pouf',
      'aviator-glasses',
      'orbit-speaker',
      'trail-bottle',
    ]);
  });

  it('searches, filters and sorts', () => {
    const { shop, product } = setup();
    expect(list(shop, { search: 'copper' })).toEqual(['barn-light']);
    expect(list(shop, { search: 'BLACK speaker' })).toEqual(['orbit-speaker']);
    expect(list(shop, { category: 'lighting' })).toEqual(['barn-light', 'glass-lamp']);
    expect(list(shop, { sort: 'price-asc' })[0]).toBe('garden-teacup');
    expect(list(shop, { sort: 'price-desc' })[0]).toBe('curve-sofa');
    expect(list(shop, { sort: 'name' })[0]).toBe('aviator-glasses');
    const bottle = product('trail-bottle');
    shop.saveProduct(admin, { ...bottle, variants: bottle.variants.map((v) => ({ ...v, stock: 0 })) });
    expect(list(shop, { inStock: true })).not.toContain('trail-bottle');
    expect(list(shop, {})).toContain('trail-bottle');
  });

  it('hides products staff took off sale', async () => {
    const { shop, product } = setup();
    shop.saveProduct(admin, { ...product('silk-pouf'), active: false });
    expect(list(shop, {})).not.toContain('silk-pouf');
    await fails(() => shop.product('silk-pouf'), 404, 'We could not find that product.');
    expect(shop.allProducts(admin).map((p) => p.slug)).toContain('silk-pouf');
  });
});

describe('input checks', () => {
  it('accepts Bangladeshi mobile numbers written in the usual ways', () => {
    for (const written of ['01712345678', '01712-345678', '01712 345678', '+8801712345678', '8801712345678'])
      expect(phone.parse(written)).toBe('01712345678');
    expect(phone.safeParse('01212345678').error?.issues[0].message).toBe(
      'Enter a Bangladeshi mobile number, such as 01712 345678.',
    );
  });

  it('checks an order with messages for shoppers', () => {
    const result = orderSchema.safeParse({
      items: [],
      email: 'not-an-email',
      address: { name: '', phone: '01712345678', line1: 'x', area: 'y', district: 'Atlantis' },
      paymentMethod: 'card',
      requestKey: 'nope',
    });
    const messages = result.error?.issues.map((issue) => issue.message);
    expect(messages).toEqual(
      expect.arrayContaining([
        'Your cart is empty.',
        'Enter a valid email address.',
        'Name is required.',
        'Choose a district.',
        'Choose how to pay.',
      ]),
    );
    expect(orderInput([{ variantId: 1, qty: 1 }], { coupon: ' box10 ' }).coupon).toBe('BOX10');
    expect(orderInput([{ variantId: 1, qty: 1 }], { coupon: '' }).coupon).toBeNull();
  });

  it('checks settings and coupons', () => {
    expect(settingsSchema.safeParse({ ...DEFAULT_SETTINGS, insideDhakaCents: -1 }).error?.issues[0].message).toBe(
      'Delivery amounts must be between ৳0 and ৳1,00,000.',
    );
    expect(settingsSchema.safeParse({ ...DEFAULT_SETTINGS, paymentMethods: [] }).error?.issues[0].message).toBe(
      'Keep at least one way to pay.',
    );
    expect(settingsSchema.parse(DEFAULT_SETTINGS)).toEqual(DEFAULT_SETTINGS);
    expect(couponSchema.parse({ code: 'eid20', percentOff: 20, minSubtotalCents: 0 }).code).toBe('EID20');
    expect(couponSchema.safeParse({ code: 'E!', percentOff: 20, minSubtotalCents: 0 }).error?.issues[0].message).toBe(
      'A code has 3 to 20 letters and numbers.',
    );
    expect(couponSchema.safeParse({ code: 'EID', percentOff: 101, minSubtotalCents: 0 }).error?.issues[0].message).toBe(
      'The discount must be between 1 and 100.',
    );
  });

  it('accepts every sample product', () => {
    for (const product of SEED_PRODUCTS) expect(productSchema.safeParse(product).success).toBe(true);
  });
});

describe('memory store', () => {
  it('hands out copies, so changing one changes nothing in the shop', () => {
    const { store } = setup();
    const products = store.products();
    products[0].variants[0].stock = 999;
    expect(store.products()[0].variants[0].stock).toBe(6);
  });

  it('puts everything back when a transaction fails', () => {
    const { store, colour } = setup();
    const lamp = colour('glass-lamp', 'Umber');
    expect(() =>
      store.transaction(() => {
        store.takeStock(lamp.id, 5);
        throw new Error('Something broke');
      }),
    ).toThrow('Something broke');
    expect(colour('glass-lamp', 'Umber').stock).toBe(12);
    expect(store.takeStock(lamp.id, 13)).toBe(false);
  });
});
