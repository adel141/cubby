import { formatMoney } from '../../../core/config';
import type { Quote } from '../../../core/types';

type Sums = Pick<Quote, 'subtotalCents' | 'discountCents' | 'couponCode' | 'shippingCents' | 'totalCents'>;

/** Subtotal, code, delivery and total, for a quote or an order. Before a district is chosen, delivery is for Dhaka. */
export function Totals({ quote, estimate = false }: { quote: Sums; estimate?: boolean }) {
  return (
    <dl className="totals">
      <div>
        <dt>Subtotal</dt>
        <dd>{formatMoney(quote.subtotalCents)}</dd>
      </div>
      {quote.discountCents > 0 && (
        <div>
          <dt>Code {quote.couponCode}</dt>
          <dd>−{formatMoney(quote.discountCents)}</dd>
        </div>
      )}
      <div>
        <dt>{estimate && quote.shippingCents ? 'Delivery in Dhaka' : 'Delivery'}</dt>
        <dd>{quote.shippingCents ? formatMoney(quote.shippingCents) : 'Free'}</dd>
      </div>
      <div className="total">
        <dt>Total</dt>
        <dd>{formatMoney(quote.totalCents)}</dd>
      </div>
    </dl>
  );
}
