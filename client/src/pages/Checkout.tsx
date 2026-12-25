import { useRef, useState } from 'react';
import { Link } from 'react-router';
import { DISTRICTS, formatMoney } from '../../../core/config';
import { ShopError } from '../../../core/errors';
import type { PaymentMethod } from '../../../core/types';
import { api } from '../api';
import type { CaptchaAnswer } from '../api/types';
import { Captcha } from '../components/Captcha';
import { MethodChoice, useGo } from '../components/Payment';
import { EmptyPanel, Field, Loading, Problem } from '../components/Pieces';
import { Totals } from '../components/Totals';
import { useCart, useQuote } from '../state/cart';
import { errorText, useLoad } from '../state/load';
import { useSession } from '../state/session';
import { useTitle } from '../state/shop';

/**
 * Where it goes, how to pay, and the robot check. The shop prices the order again from its own catalogue; this page
 * sends only colours and quantities. Online payments then go to the provider's page.
 */
export function Checkout() {
  useTitle('Check out');
  const cart = useCart();
  const { user, ready } = useSession();
  const go = useGo();
  const [district, setDistrict] = useState<string | null>(null);
  const { data: quote, error: quoteError, reload } = useQuote(district);
  const { data: methods, error: methodsError } = useLoad(() => api.paymentMethods(), []);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [answer, setAnswer] = useState<CaptchaAnswer>(null);
  const [round, setRound] = useState(0);
  // One key for each order this page places, so a request sent twice places it once.
  const requestKey = useRef(crypto.randomUUID());

  if (cart.items.length === 0)
    return (
      <EmptyPanel title="Your cart is empty">
        <Link className="button" to="/shop">
          Shop everything
        </Link>
      </EmptyPanel>
    );
  if (quoteError || methodsError) return <Problem>{quoteError ?? methodsError}</Problem>;
  if (!quote || !methods || !ready) return <Loading />;

  return (
    <>
      <h1>Check out</h1>
      <form
        className="split"
        onSubmit={async (event) => {
          event.preventDefault();
          const form = new FormData(event.currentTarget);
          const field = (name: string) => String(form.get(name) ?? '');
          const method = field('method') as PaymentMethod;
          setBusy(true);
          setError(null);
          try {
            const order = await api.placeOrder(
              {
                items: cart.items,
                coupon: cart.coupon,
                email: field('email'),
                address: {
                  name: field('name'),
                  phone: field('phone'),
                  line1: field('line1'),
                  area: field('area'),
                  district: field('district'),
                },
                paymentMethod: method,
                requestKey: requestKey.current,
              },
              answer,
            );
            const next =
              method === 'cash_on_delivery'
                ? `/order/${order.token}?new=1`
                : await api.startPayment(order.token, method).then(
                    (started) => started.redirectUrl,
                    () => `/order/${order.token}?from=payment`,
                  );
            await go(next);
            cart.clear();
          } catch (failure) {
            // Refused, so nothing was placed: the next try is a new order. After a lost answer, the same key finds
            // the order if it was placed after all.
            if (failure instanceof ShopError && failure.status > 0 && failure.status < 500)
              requestKey.current = crypto.randomUUID();
            setError(errorText(failure));
            setBusy(false);
            setRound((n) => n + 1);
            reload();
          }
        }}
      >
        <div className="form">
          <h2>Where should it go?</h2>
          <Field label="Email" hint="Used for this order only.">
            {(id) => <input id={id} name="email" type="email" autoComplete="email" required defaultValue={user?.email} />}
          </Field>
          <Field label="Full name">
            {(id) => <input id={id} name="name" autoComplete="name" required defaultValue={user?.name} />}
          </Field>
          <Field label="Mobile number" hint="The courier calls this number.">
            {(id) => (
              <input id={id} name="phone" type="tel" autoComplete="tel" placeholder="01712 345678" required />
            )}
          </Field>
          <Field label="House, road and flat">
            {(id) => <input id={id} name="line1" autoComplete="street-address" required />}
          </Field>
          <div className="pair">
            <Field label="Area or thana">
              {(id) => <input id={id} name="area" autoComplete="address-level3" required />}
            </Field>
            <Field label="District">
              {(id) => (
                <select
                  id={id}
                  name="district"
                  required
                  value={district ?? ''}
                  onChange={(event) => setDistrict(event.target.value)}
                >
                  <option value="" disabled>
                    Choose
                  </option>
                  {DISTRICTS.map((name) => (
                    <option key={name}>{name}</option>
                  ))}
                </select>
              )}
            </Field>
          </div>
          <MethodChoice options={methods} />
        </div>
        <aside className="panel">
          <h2>Your order</h2>
          <ul className="summary">
            {quote.lines.map((line) => (
              <li key={line.variantId}>
                <span>
                  {line.qty} × {line.name}, {line.variantName}
                </span>
                <b>{formatMoney(line.lineCents)}</b>
              </li>
            ))}
          </ul>
          <Totals quote={quote} estimate={!district} />
          <Captcha key={round} purpose="checkout" onAnswer={setAnswer} />
          <Problem>{error ?? quote.problems.join(' ')}</Problem>
          <button disabled={busy || quote.problems.length > 0}>
            {busy ? 'Placing your order' : `Place order, ${formatMoney(quote.totalCents)}`}
          </button>
        </aside>
      </form>
    </>
  );
}
