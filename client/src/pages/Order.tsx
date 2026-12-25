import { useState } from 'react';
import { Link, useParams, useSearchParams } from 'react-router';
import { formatMoney } from '../../../core/config';
import { HAPPY_PATH, STATUS_NAMES, shopperCanCancel } from '../../../core/orderStatus';
import { api } from '../api';
import { FinishPaying, paymentLine } from '../components/Payment';
import { ConfirmButton, EmptyPanel, Loading, Problem } from '../components/Pieces';
import { Totals } from '../components/Totals';
import { formatWhen } from '../names';
import { errorText, useLoad } from '../state/load';
import { useTitle } from '../state/shop';

/**
 * An order, found by the secret token in its address. Whoever has the address can follow it and cancel it until it is
 * packed. Coming back from a payment page adds ?from=payment; a new cash order adds ?new=1.
 */
export function Order() {
  const { token = '' } = useParams();
  const [params] = useSearchParams();
  const { data: order, error, reload } = useLoad(() => api.order(token), [token]);
  const [problem, setProblem] = useState<string | null>(null);
  useTitle(order ? `Order ${order.number}` : 'Order');

  if (error)
    return (
      <EmptyPanel title="Order not found">
        <p>{error}</p>
        <Link className="button" to="/shop">
          Back to the shop
        </Link>
      </EmptyPanel>
    );
  if (!order) return <Loading />;

  const fresh = params.has('new') || params.has('from');
  const steps = order.status === 'cancelled' ? order.events.map((event) => event.status) : HAPPY_PATH;
  const cancel = () =>
    api
      .cancelOrder(token)
      .then(
        () => setProblem(null),
        (failure: unknown) => setProblem(errorText(failure)),
      )
      .finally(reload);

  return (
    <>
      <h1>{fresh && order.status === 'placed' ? `Thank you. Order ${order.number} is placed.` : `Order ${order.number}`}</h1>
      <ol className="steps">
        {steps.map((step) => {
          const event = order.events.find((each) => each.status === step);
          return (
            <li key={step} className={step === 'cancelled' ? 'stopped' : event ? 'done' : ''}>
              <strong>{STATUS_NAMES[step]}</strong>
              <span>{event ? formatWhen(event.at) : 'Not yet'}</span>
            </li>
          );
        })}
      </ol>
      {order.status === 'awaiting_payment' && (
        <FinishPaying order={order} returned={params.has('from')} reload={reload} />
      )}
      <div className="split">
        <section>
          <h2>What you ordered</h2>
          <ul className="summary">
            {order.lines.map((line) => (
              <li key={line.variantId}>
                <span>
                  {line.qty} × <Link to={`/product/${line.productSlug}`}>{line.name}</Link>, {line.variantName}
                </span>
                <b>{formatMoney(line.unitCents * line.qty)}</b>
              </li>
            ))}
          </ul>
          <Totals quote={order} />
        </section>
        <aside className="panel">
          <h2>Delivery</h2>
          <address>
            {[order.address.name, order.address.line1, order.address.area, order.address.district, order.address.phone].map(
              (part, index) => (
                <span key={index}>{part}</span>
              ),
            )}
          </address>
          <h2>Payment</h2>
          <p>
            {paymentLine(order)}
            {order.transactionId && (
              <>
                <br />
                Transaction {order.transactionId}
              </>
            )}
          </p>
          <Problem>{problem}</Problem>
          {shopperCanCancel(order.status) && (
            <ConfirmButton label="Cancel this order" confirm="Yes, cancel it" onConfirm={cancel} />
          )}
        </aside>
      </div>
    </>
  );
}
