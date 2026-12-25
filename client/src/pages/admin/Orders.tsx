import { useState, type FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router';
import { Config, formatMoney } from '../../../../core/config';
import { STATUS_NAMES, staffMoves } from '../../../../core/orderStatus';
import { ORDER_SHOWS, type OrderShow } from '../../../../core/schemas';
import { METHOD_NAMES, type OrderStatus, type PublicOrder, type RefundDue } from '../../../../core/types';
import { api } from '../../api';
import { paymentLine } from '../../components/Payment';
import { ConfirmButton, Loading, Problem } from '../../components/Pieces';
import { counted, formatWhen } from '../../names';
import { errorText, useLoad } from '../../state/load';
import { useTitle } from '../../state/shop';

const SHOW_NAMES: Record<OrderShow, string> = {
  all: 'All',
  to_send: 'To pack or send',
  refunds: 'Refunds to send',
  ...STATUS_NAMES,
};

/** What the button for each move says. Cancelling asks once more, so it has its own button. */
const MOVE_NAMES: Partial<Record<OrderStatus, string>> = {
  packed: 'Mark packed',
  shipped: 'Mark shipped',
  delivered: 'Mark delivered',
};

const isShow = (value: string): value is OrderShow => (ORDER_SHOWS as readonly string[]).includes(value);

const refundText = (due: RefundDue) =>
  `${formatMoney(due.amountCents)} in ${METHOD_NAMES[due.method]}${due.transactionId ? `, transaction ${due.transactionId}` : ''}`;

/**
 * Every order, newest first, a page at a time. The search, the choice of orders and the page are in the address, so
 * the dashboard can link here and the back button works.
 */
export function Orders() {
  useTitle('Orders');
  const [params, setParams] = useSearchParams();
  const search = params.get('q') ?? '';
  const asked = params.get('show') ?? '';
  const show: OrderShow = isShow(asked) ? asked : 'all';
  const page = Math.max(1, Math.floor(Number(params.get('page'))) || 1);
  const { data, error, reload } = useLoad(() => api.allOrders({ search, show, page }), [search, show, page]);
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState<number | null>(null);
  if (error) return <Problem>{error}</Problem>;
  if (!data) return <Loading />;

  const { orders, total } = data;
  const pages = Math.max(1, Math.ceil(total / Config.ordersPerPage));
  const filtered = search !== '' || show !== 'all';

  /** Changes one part of the address. A new search or choice starts again at the first page. */
  const choose = (key: string, value: string) =>
    setParams((now) => {
      if (value) now.set(key, value);
      else now.delete(key);
      if (key !== 'page') now.delete('page');
      return now;
    });

  const find = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    choose('q', String(new FormData(event.currentTarget).get('q') ?? '').trim());
  };

  const act = async (order: PublicOrder, change: () => Promise<unknown>) => {
    setBusy(order.id);
    setProblem(null);
    await change().catch((failure: unknown) => setProblem(errorText(failure)));
    setBusy(null);
    reload();
  };

  return (
    <>
      <div className="title-row">
        <h1>Orders</h1>
        <p role="status">{counted(total, 'order')}</p>
      </div>
      <div className="filters">
        <form role="search" className="find" onSubmit={find}>
          <input
            key={search}
            name="q"
            type="search"
            aria-label="Search orders"
            placeholder="Number, name, phone, email or product"
            defaultValue={search}
            maxLength={100}
          />
          <button>Search</button>
        </form>
        <select aria-label="Show" value={show} onChange={(event) => choose('show', event.target.value === 'all' ? '' : event.target.value)}>
          {ORDER_SHOWS.map((choice) => (
            <option key={choice} value={choice}>
              {SHOW_NAMES[choice]}
            </option>
          ))}
        </select>
      </div>
      <Problem>{problem}</Problem>
      {total === 0 && (
        <section className="panel empty">
          <h2>{filtered ? 'No orders match' : 'No orders yet'}</h2>
          {filtered ? (
            <button type="button" onClick={() => setParams({})}>
              Show all orders
            </button>
          ) : (
            <p>New orders appear here as soon as they are placed.</p>
          )}
        </section>
      )}
      {total > 0 && orders.length === 0 && <p>There are no more orders on this page.</p>}
      <ul className="rows">
        {orders.map((order) => (
          <li key={order.id}>
            <div>
              <Link to={`/order/${order.token}`}>{order.number}</Link>
              <span>{formatWhen(order.createdAt)}</span>
            </div>
            <div>
              <strong>
                {order.address.name}, {order.address.phone}
              </strong>
              <span>{order.lines.map((line) => `${line.qty} × ${line.name}`).join(', ')}</span>
            </div>
            <div>
              <strong>{formatMoney(order.totalCents)}</strong>
              <span>{paymentLine(order)}</span>
            </div>
            <span className={`tag ${order.status}`}>{STATUS_NAMES[order.status]}</span>
            {order.refundsDue.length > 0 && (
              <div className="refund">
                <span>Refund {order.refundsDue.map(refundText).join('; ')}</span>
                <ConfirmButton
                  label="Mark refunded"
                  confirm="Yes, I sent the money"
                  about={order.number}
                  disabled={busy === order.id}
                  onConfirm={() => act(order, () => api.markRefunded(order.id))}
                />
              </div>
            )}
            <div className="buttons">
              {staffMoves(order.status).map((next) =>
                next === 'cancelled' ? (
                  <ConfirmButton
                    key={next}
                    label="Cancel"
                    confirm="Cancel order"
                    about={order.number}
                    disabled={busy === order.id}
                    onConfirm={() => act(order, () => api.moveOrder(order.id, next))}
                  />
                ) : (
                  <button
                    key={next}
                    type="button"
                    aria-label={`${MOVE_NAMES[next]} ${order.number}`}
                    disabled={busy === order.id}
                    onClick={() => act(order, () => api.moveOrder(order.id, next))}
                  >
                    {MOVE_NAMES[next]}
                  </button>
                ),
              )}
            </div>
          </li>
        ))}
      </ul>
      {(pages > 1 || page > 1) && (
        <div className="pager">
          <button type="button" className="quiet" disabled={page <= 1} onClick={() => choose('page', String(page - 1))}>
            Newer
          </button>
          <span>
            Page {page} of {pages}
          </span>
          <button type="button" className="quiet" disabled={page >= pages} onClick={() => choose('page', String(page + 1))}>
            Older
          </button>
        </div>
      )}
    </>
  );
}
