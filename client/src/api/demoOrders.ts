import { DISTRICTS, HOME_DISTRICT } from '../../../core/config';
import type { MemoryStore } from '../../../core/memoryStore';
import { HAPPY_PATH } from '../../../core/orderStatus';
import { priceCart } from '../../../core/pricing';
import type { NewOrder, OrderEvent, PaymentMethod } from '../../../core/types';

// Made-up orders for the demo's admin area, so its dashboard and lists have something to show. The real shop never
// has these: its numbers are real. The admin area says that these are samples.

const HOUR = 3_600_000;
/** Cash twice, as most shoppers here pay that way. */
const METHODS: readonly PaymentMethod[] = ['bkash', 'cash_on_delivery', 'nagad', 'cash_on_delivery', 'bkash'];
/** The one sample whose money was taken after it was cancelled, so the refunds list has an entry. */
const REFUND_DUE = 57;

/** 64 orders over the last two months, oldest first. The same ones every time. */
export function sampleOrders(store: MemoryStore): NewOrder[] {
  let seed = 7;
  const random = (below: number) => {
    seed = (seed * 0x41c64e6d + 12345) % 0x80000000;
    return Math.floor((seed / 0x80000000) * below);
  };
  const products = store.products();
  return Array.from({ length: 64 }, (_, n) => (n < 3 ? 2 + n * 7 : 24 + random(1416)))
    .sort((a, b) => b - a)
    .map((hoursAgo, n) => {
      const who = 1 + random(24);
      const items = Array.from({ length: 1 + random(3) }, () => products[random(products.length)]).map((product) => ({
        variantId: product.variants[random(product.variants.length)].id,
        qty: 1 + random(2),
      }));
      const district = random(5) < 3 ? HOME_DISTRICT : DISTRICTS[random(DISTRICTS.length)];
      const quote = priceCart(items, products, null, undefined, district, store.settings());
      const picked = METHODS[random(METHODS.length)];
      const placed = Date.now() - hoursAgo * HOUR;
      const at = (hours: number) => new Date(placed + hours * HOUR).toISOString();
      const refundDue = n === REFUND_DUE;
      const cancelled = refundDue || (hoursAgo > 48 && random(12) === 0);
      const events: OrderEvent[] = cancelled
        ? [
            { status: 'placed', at: at(0) },
            { status: 'cancelled', at: at(3) },
          ]
        : HAPPY_PATH.filter((_, step) => step * 26 < hoursAgo).map((status, step) => ({ status, at: at(step * 26) }));
      const status = events[events.length - 1].status;
      const paidOnline = picked !== 'cash_on_delivery' || refundDue;
      const method: PaymentMethod = paidOnline && picked === 'cash_on_delivery' ? 'bkash' : picked;
      return {
        token: crypto.randomUUID(),
        requestKey: crypto.randomUUID(),
        userId: null,
        email: `sample${who}@demo.example`,
        address: {
          name: `Sample customer ${who}`,
          phone: `017000000${String(who).padStart(2, '0')}`,
          line1: `House ${who}, Road 2`,
          area: 'Sample area',
          district,
        },
        lines: quote.lines.map(({ variantId, productSlug, name, variantName, unitCents, qty }) => ({
          variantId,
          productSlug,
          name,
          variantName,
          unitCents,
          qty,
        })),
        events,
        subtotalCents: quote.subtotalCents,
        discountCents: 0,
        shippingCents: quote.shippingCents,
        totalCents: quote.totalCents,
        couponCode: null,
        paymentMethod: method,
        paymentStatus: refundDue
          ? 'paid'
          : cancelled
            ? paidOnline
              ? 'refunded'
              : 'unpaid'
            : paidOnline || status === 'delivered'
              ? 'paid'
              : 'unpaid',
        payments:
          method === 'cash_on_delivery'
            ? []
            : [
                {
                  id: `SAMPLE${n}`,
                  method,
                  reference: `sample-${n}`,
                  transactionId: `SAMPLE${1000 + n}`,
                  amountCents: quote.totalCents,
                  status: refundDue ? 'refund_due' : cancelled ? 'refunded' : 'paid',
                  createdAt: at(0),
                },
              ],
        status,
        createdAt: at(0),
      };
    });
}
