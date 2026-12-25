import { useState } from 'react';
import { Link } from 'react-router';
import { formatMoney } from '../../../../core/config';
import { STATUS_NAMES } from '../../../../core/orderStatus';
import { METHOD_NAMES, type Dashboard as Numbers } from '../../../../core/types';
import { api } from '../../api';
import { Bars, SalesChart } from '../../components/Charts';
import { Loading, Problem } from '../../components/Pieces';
import { formatWhen } from '../../names';
import { useLoad } from '../../state/load';
import { useTitle } from '../../state/shop';

const PERIODS = [7, 30, 90];

/** How sales compare with the same number of days just before. */
function comparison({ salesCents, before }: Numbers, days: number) {
  if (!before.salesCents) return `No sales in the ${days} days before`;
  const change = Math.round((salesCents / before.salesCents - 1) * 100);
  if (change === 0) return `The same as the ${days} days before`;
  return `${Math.abs(change)}% ${change > 0 ? 'more' : 'less'} than the ${days} days before`;
}

/** The shop at a glance. Every number is real; an empty shop shows zeros and says so. */
export function Dashboard() {
  useTitle('Dashboard');
  const [days, setDays] = useState(30);
  // The period comes back with its numbers, so the words always match what is shown.
  const { data, error } = useLoad(async () => ({ numbers: await api.dashboard(days), period: days }), [days]);
  if (error) return <Problem>{error}</Problem>;
  if (!data) return <Loading />;
  const { numbers, period } = data;
  const lowStock = numbers.lowStock;

  return (
    <>
      <div className="title-row">
        <h1>Dashboard</h1>
        <div className="chips" role="group" aria-label="Period">
          {PERIODS.map((choice) => (
            <button key={choice} type="button" aria-pressed={days === choice} onClick={() => setDays(choice)}>
              {choice} days
            </button>
          ))}
        </div>
      </div>
      <div className="tiles">
        <div className="panel deep">
          Sales
          <b>{formatMoney(numbers.salesCents)}</b>
          <small>{comparison(numbers, period)}</small>
        </div>
        <div className="panel">
          Orders
          <b>{numbers.orders}</b>
          <small>
            {numbers.orders
              ? `${formatMoney(Math.round(numbers.salesCents / numbers.orders / 100) * 100)} each on average`
              : 'None yet in this time'}
          </small>
        </div>
        <Link className="panel bright" to="/admin/orders?show=to_send">
          To pack or send
          <b>{numbers.toSend}</b>
          <small>{numbers.toSend ? 'Open these orders' : 'All done'}</small>
        </Link>
        <Link className="panel" to="/admin/orders?show=refunds">
          Refunds to send
          <b>{numbers.refundsDue}</b>
          <small>{numbers.refundsDue ? 'Open these orders' : 'None are waiting'}</small>
        </Link>
      </div>
      <section className="panel">
        <h2>Sales each day</h2>
        <SalesChart days={numbers.days} />
      </section>
      <div className="boards">
        <section className="panel">
          <h2>Best sellers</h2>
          {numbers.bestSellers.length === 0 && <p>Nothing sold yet in this time.</p>}
          <Bars
            bars={numbers.bestSellers.map((seller) => ({
              name: seller.name,
              size: seller.qty,
              text: `${seller.qty} sold`,
              to: `/product/${seller.slug}`,
            }))}
          />
        </section>
        <section className="panel">
          <h2>Orders by status</h2>
          <Bars
            bars={numbers.statuses.map((row) => ({
              name: STATUS_NAMES[row.status],
              size: row.orders,
              text: String(row.orders),
              to: `/admin/orders?show=${row.status}`,
            }))}
          />
        </section>
        <section className="panel">
          <h2>Sales by payment</h2>
          <Bars
            bars={numbers.methods.map((row) => ({
              name: METHOD_NAMES[row.method],
              size: row.salesCents,
              text: formatMoney(row.salesCents),
            }))}
          />
        </section>
        <section className="panel">
          <h2>Low stock</h2>
          {lowStock.length === 0 && <p>Everything has enough stock.</p>}
          <ul className="short">
            {lowStock.slice(0, 6).map((row) => (
              <li key={`${row.productId} ${row.variant}`}>
                <Link to={`/admin/products/${row.productId}`}>
                  {row.product}, {row.variant}
                </Link>
                <b>{row.stock === 0 ? 'Sold out' : `${row.stock} left`}</b>
              </li>
            ))}
          </ul>
          {lowStock.length > 6 && <Link to="/admin/products?show=low">See all {lowStock.length}</Link>}
        </section>
      </div>
      <section className="panel">
        <h2>Latest orders</h2>
        {numbers.latest.length === 0 && <p>New orders appear here as soon as they are placed.</p>}
        <ul className="short latest">
          {numbers.latest.map((order) => (
            <li key={order.id}>
              <Link to={`/order/${order.token}`}>{order.number}</Link>
              <span>{order.address.name}</span>
              <span>{formatWhen(order.createdAt)}</span>
              <span>{STATUS_NAMES[order.status]}</span>
              <b>{formatMoney(order.totalCents)}</b>
            </li>
          ))}
        </ul>
      </section>
    </>
  );
}
