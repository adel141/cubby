import { useState, type PointerEvent } from 'react';
import { Link } from 'react-router';
import { formatMoney } from '../../../core/config';
import type { DaySales } from '../../../core/types';
import { counted } from '../names';

// The dashboard's charts. They use one colour, --chart, and write their numbers out: the daily sales have a table
// under them, and each bar has its name and number beside it. Never fill an empty chart with made-up numbers.

const shortDay = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' });
const longDay = new Intl.DateTimeFormat('en-GB', { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'UTC' });

/** Days arrive as 2026-01-31, already days in Bangladesh, so they are read and shown in UTC to keep the date. */
const day = (date: string) => new Date(`${date}T00:00:00Z`);

/** A round gap between the lines behind the bars: 1, 2 or 5 times a power of ten, for at most five gaps. */
function lineStep(most: number) {
  const power = 10 ** Math.floor(Math.log10(most / 2));
  return [1, 2, 5].map((n) => n * power).find((step) => most / step <= 5) ?? 10 * power;
}

/**
 * Sales for each day as bars, oldest on the left. The day under the pointer, or picked with the arrow keys, shows its
 * sales, orders and date in a tip. A table under the chart holds every number.
 */
export function SalesChart({ days }: { days: DaySales[] }) {
  const [picked, setPicked] = useState<number | null>(null);
  // At least ৳1,000 high, so a few small sales do not look like a full chart.
  const most = Math.max(...days.map((sales) => sales.salesCents), 100_000);
  const step = lineStep(most);
  const top = Math.ceil(most / step) * step;
  const lines = Array.from({ length: top / step + 1 }, (_, n) => n * step);
  // Every day is named in a week; longer periods name about four days, counting back from today.
  const nameEvery = days.length <= 7 ? 1 : Math.ceil(days.length / 4);
  const last = days.length - 1;
  const shown = picked === null ? undefined : days[picked];
  const place = (((picked ?? 0) + 0.5) / days.length) * 100;

  const pickAt = (event: PointerEvent<HTMLDivElement>) => {
    const { left, width } = event.currentTarget.getBoundingClientRect();
    setPicked(Math.min(last, Math.max(0, Math.floor(((event.clientX - left) / width) * days.length))));
  };

  return (
    <>
      <div className="sales-chart">
        <div className="sales-lines" aria-hidden="true">
          {lines.map((cents) => (
            <span key={cents} style={{ bottom: `${(cents / top) * 100}%` }}>
              {formatMoney(cents)}
            </span>
          ))}
        </div>
        <div
          className="sales-days"
          tabIndex={0}
          role="group"
          aria-label="Sales for each day. Use the left and right arrow keys."
          onPointerMove={pickAt}
          onPointerDown={pickAt}
          onPointerLeave={() => setPicked(null)}
          onKeyDown={(event) => {
            const move = event.key === 'ArrowLeft' ? -1 : event.key === 'ArrowRight' ? 1 : 0;
            if (!move) return;
            event.preventDefault();
            setPicked((now) => Math.min(last, Math.max(0, (now ?? last) + move)));
          }}
          onFocus={() => setPicked((now) => now ?? last)}
          onBlur={() => setPicked(null)}
        >
          {days.map((sales, n) => (
            <span key={sales.date} className={n === picked ? 'on' : ''}>
              <i style={{ height: `${(sales.salesCents / top) * 100}%` }} />
              {(last - n) % nameEvery === 0 && <small>{shortDay.format(day(sales.date))}</small>}
            </span>
          ))}
          <div className="tip" role="status" hidden={!shown} style={{ left: `${place}%`, translate: `${-place}% 0` }}>
            {shown && (
              <>
                <b>{formatMoney(shown.salesCents)}</b>
                {counted(shown.orders, 'order')}
                <br />
                {longDay.format(day(shown.date))}
              </>
            )}
          </div>
        </div>
      </div>
      <details>
        <summary>Show as a table</summary>
        {/* Long periods scroll inside this box, so it takes keyboard focus to scroll with the arrow keys. */}
        <div className="table" tabIndex={0} role="region" aria-label="Sales for each day, as a table">
          <table>
            <thead>
              <tr>
                <th>Day</th>
                <th>Orders</th>
                <th>Sales</th>
              </tr>
            </thead>
            <tbody>
              {days.toReversed().map((sales) => (
                <tr key={sales.date}>
                  <td>{shortDay.format(day(sales.date))}</td>
                  <td>{sales.orders}</td>
                  <td>{formatMoney(sales.salesCents)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </>
  );
}

export interface Bar {
  name: string;
  /** What the bar's length shows. The largest fills the row. */
  size: number;
  /** The number written beside the bar. */
  text: string;
  /** Where the name leads, if anywhere. */
  to?: string;
}

/** Bars across the page, each with its name and number written out, so nothing depends on reading lengths. */
export function Bars({ bars }: { bars: Bar[] }) {
  const most = Math.max(...bars.map((bar) => bar.size), 1);
  return (
    <ul className="bars">
      {bars.map(({ name, size, text, to }) => (
        <li key={to ?? name}>
          <span>{to ? <Link to={to}>{name}</Link> : name}</span>
          <b>{text}</b>
          <i style={{ width: `${(size / most) * 100}%` }} />
        </li>
      ))}
    </ul>
  );
}
