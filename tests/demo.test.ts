import { describe, expect, it } from 'vitest';
import { demoApi as api } from '../client/src/api/demo';
import { sampleOrders } from '../client/src/api/demoOrders';
import { ShopError } from '../core/errors';
import { MemoryStore } from '../core/memoryStore';
import { canMove } from '../core/orderStatus';
import { SEED_COUPONS, SEED_PRODUCTS } from '../core/seed';
import type { NewOrder } from '../core/types';

// The one-file demo: its made-up orders, and the ShopApi that runs core/ in the page.

const address = { name: 'Rahim Uddin', phone: '01712345678', line1: 'House 4, Road 7', area: 'Dhanmondi', district: 'Dhaka' };

describe('the sample orders', () => {
  const orders = sampleOrders(new MemoryStore(SEED_PRODUCTS, SEED_COUPONS));

  it('are the same 64 every time, oldest first', () => {
    // Times follow the clock, and tokens are new each time.
    const lasting = (list: NewOrder[]) =>
      list.map(({ token: _, requestKey: __, createdAt: ___, events, payments, ...rest }) => ({
        ...rest,
        events: events.map((event) => event.status),
        payments: payments.map(({ createdAt: _, ...payment }) => payment),
      }));
    expect(orders).toHaveLength(64);
    expect(lasting(sampleOrders(new MemoryStore(SEED_PRODUCTS, SEED_COUPONS)))).toEqual(lasting(orders));
    const times = orders.map((order) => Date.parse(order.createdAt));
    expect(times).toEqual([...times].sort((a, b) => a - b));
  });

  it('follow the rules of a real order', () => {
    for (const order of orders) {
      expect(order.lines.length).toBeGreaterThan(0);
      expect(order.events[0].status).toBe('placed');
      for (let i = 1; i < order.events.length; i++)
        expect(canMove(order.events[i - 1].status, order.events[i].status)).toBe(true);
      expect(order.status).toBe(order.events[order.events.length - 1].status);
      expect(order.subtotalCents).toBe(order.lines.reduce((sum, line) => sum + line.unitCents * line.qty, 0));
      expect(order.totalCents).toBe(order.subtotalCents - order.discountCents + order.shippingCents);
      if (order.paymentMethod === 'cash_on_delivery') {
        expect(order.payments).toEqual([]);
        expect(order.paymentStatus).toBe(order.status === 'delivered' ? 'paid' : 'unpaid');
      } else {
        expect(order.payments.map((payment) => payment.amountCents)).toEqual([order.totalCents]);
      }
    }
  });

  it('include one refund due, for a cancelled order', () => {
    const due = orders.filter((order) => order.payments.some((payment) => payment.status === 'refund_due'));
    expect(due.map((order) => order.status)).toEqual(['cancelled']);
  });
});

describe('the demo ShopApi', () => {
  it('has no real accounts', async () => {
    await expect(api.register({ name: 'Rahim', email: 'rahim@example.com', password: 'a long password' }, null)).rejects.toThrow(
      'The demo has no real accounts. This works in the real shop.',
    );
    await expect(api.login({ email: 'rahim@example.com', password: 'demo' }, null)).rejects.toMatchObject({ status: 401 });
    expect(await api.session()).toBeNull();
  });

  it('answers a failed input check with a message for the shopper', async () => {
    const failure = await api.quote([], null, 'Atlantis').catch((error: unknown) => error);
    expect(failure).toBeInstanceOf(ShopError);
    expect(failure).toMatchObject({ status: 400 });
  });

  it('opens the staff pages only to the sample admin, and notes their changes', async () => {
    await expect(api.dashboard(30)).rejects.toMatchObject({ status: 401 });
    await api.login({ email: 'customer@demo.example', password: 'demo' }, null);
    await expect(api.allOrders({ search: '', show: 'all', page: 1 })).rejects.toMatchObject({ status: 403 });

    const admin = await api.login({ email: 'admin@demo.example', password: 'demo' }, null);
    expect(admin.role).toBe('admin');
    expect((await api.allOrders({ search: '', show: 'all', page: 1 })).total).toBe(64);
    expect((await api.dashboard(30)).refundsDue).toBe(1);
    await api.saveCoupon({ code: 'eid10', percentOff: 10, minSubtotalCents: 0 });
    const kinds = (await api.security()).events.map((event) => [event.kind, event.detail]);
    expect(kinds.slice(0, 2)).toEqual([
      ['coupon saved', 'EID10, 10% off'],
      ['admin signed in', null],
    ]);
    await api.logout();
    expect(await api.session()).toBeNull();
  });

  it('takes an online order through the pretend payment page', async () => {
    const [product] = await api.products();
    const order = await api.placeOrder(
      {
        items: [{ variantId: product.variants[0].id, qty: 1 }],
        coupon: null,
        email: 'rahim@example.com',
        address,
        paymentMethod: 'bkash',
        requestKey: crypto.randomUUID(),
      },
      null,
    );
    expect(order.status).toBe('awaiting_payment');
    expect(order).not.toHaveProperty('requestKey');
    expect(await api.startPayment(order.token, 'bkash')).toEqual({ redirectUrl: `/test-payment/${order.token}` });
    const paid = await api.finishTestPayment(order.token, true);
    expect(paid).toMatchObject({ status: 'placed', paymentStatus: 'paid' });
  });

  it('keeps uploads in the page and finds sample files beside it', async () => {
    const path = await api.uploadFile(new File(['model'], 'chair.glb'));
    expect(path).toMatch(/^\/uploads\/demo-\d+\.glb$/);
    expect(api.fileUrl(path)).toMatch(/^blob:/);
    expect(api.fileUrl('/products/curve-sofa-champagne-1.webp')).toBe('products/curve-sofa-champagne-1.webp');
  });
});
