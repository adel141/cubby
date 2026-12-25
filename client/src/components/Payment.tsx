import { useState } from 'react';
import { useNavigate } from 'react-router';
import { Config, formatMoney } from '../../../core/config';
import { METHOD_NAMES, type MethodOption, type PaymentMethod, type PublicOrder } from '../../../core/types';
import { api } from '../api';
import { errorText, useLoad } from '../state/load';
import { Loading, Problem } from './Pieces';

// Choosing how to pay, and finishing a payment that has not arrived. Shoppers type PINs and codes only on the
// provider's own page, never here.

const METHOD_HINTS: Record<PaymentMethod, string> = {
  bkash: 'You go to bKash to approve the payment, then come back here.',
  nagad: 'You go to Nagad to approve the payment, then come back here.',
  cash_on_delivery: 'Pay the courier when your order arrives.',
};

export const Badge = ({ method }: { method: PaymentMethod }) => (
  <span className={`badge ${method}`}>{method === 'cash_on_delivery' ? 'Cash' : METHOD_NAMES[method]}</span>
);

/** "bKash, Nagad or cash on delivery". */
export const methodList = (options: MethodOption[]) =>
  options
    .map((option) => METHOD_NAMES[option.method])
    .join(', ')
    .replace(/, ([^,]*)$/, ' or $1')
    .replace('Cash', 'cash');

/** Radio buttons named "method", for the form around them. */
export function MethodChoice({ options, preferred }: { options: MethodOption[]; preferred?: PaymentMethod }) {
  if (options.length === 0) return <Problem>There is no way to pay right now. Please try again later.</Problem>;
  const chosen = options.some((option) => option.method === preferred) ? preferred : options[0].method;
  return (
    <fieldset className="methods">
      <legend>How would you like to pay?</legend>
      {options.map(({ method, test }) => (
        <label key={method}>
          <input type="radio" name="method" value={method} defaultChecked={method === chosen} />
          <span>
            <strong>{METHOD_NAMES[method]}</strong>
            {test ? 'Pretend payment for trying the shop. No money moves.' : METHOD_HINTS[method]}
          </span>
          <Badge method={method} />
        </label>
      ))}
    </fieldset>
  );
}

/** Goes to a page of the shop, or out to a payment provider's page. */
export function useGo() {
  const navigate = useNavigate();
  return async (address: string) => {
    if (address.startsWith('/')) await navigate(address, { replace: true });
    else window.location.assign(address);
  };
}

/** What happened to the money, in a few words. */
export function paymentLine(order: PublicOrder) {
  const method = METHOD_NAMES[order.paymentMethod];
  const cash = order.paymentMethod === 'cash_on_delivery';
  if (order.refundsDue.length)
    return `Refund on its way, ${formatMoney(order.refundsDue.reduce((sum, due) => sum + due.amountCents, 0))}`;
  if (order.paymentStatus === 'refunded') return `Refunded to ${method}`;
  if (order.status === 'cancelled') return 'Nothing was charged';
  if (order.paymentStatus === 'paid') return cash ? 'Paid in cash' : `Paid with ${method}`;
  return cash ? method : 'Not paid yet';
}

/** For an order still waiting: try paying again, another way, or ask the shop to check once more. */
export function FinishPaying({ order, returned, reload }: { order: PublicOrder; returned: boolean; reload: () => void }) {
  const go = useGo();
  const { data: options } = useLoad(() => api.paymentMethods(), []);
  const [message, setMessage] = useState<string | null>(
    returned ? 'We have not received a payment for this order yet.' : null,
  );
  const [busy, setBusy] = useState(false);
  if (!options) return <Loading />;

  const run = async (work: () => Promise<void>) => {
    setBusy(true);
    setMessage(null);
    await work().catch((failure: unknown) => setMessage(errorText(failure)));
    setBusy(false);
    reload();
  };

  return (
    <form
      className="panel finish"
      onSubmit={(event) => {
        event.preventDefault();
        const method = new FormData(event.currentTarget).get('method') as PaymentMethod;
        void run(async () => go((await api.startPayment(order.token, method)).redirectUrl));
      }}
    >
      <h2>Finish paying {formatMoney(order.totalCents)}</h2>
      <p>Your items are held for {Config.paymentWindowMinutes} minutes.</p>
      <Problem>{message}</Problem>
      <MethodChoice options={options} preferred={order.paymentMethod} />
      <div className="buttons">
        <button disabled={busy}>Continue</button>
        <button
          type="button"
          className="quiet"
          disabled={busy}
          onClick={() =>
            void run(async () => {
              const { status } = await api.checkPayment(order.token);
              if (status === 'awaiting_payment')
                setMessage('Still no payment. If you have paid, wait a minute and check again.');
            })
          }
        >
          I have paid, check again
        </button>
      </div>
    </form>
  );
}
