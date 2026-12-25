import { useState } from 'react';
import { formatMoney } from '../../../../core/config';
import type { CouponUse } from '../../../../core/types';
import { api } from '../../api';
import { ConfirmButton, Field, Loading, Problem } from '../../components/Pieces';
import { counted } from '../../names';
import { errorText, useLoad } from '../../state/load';
import { useTitle } from '../../state/shop';

/** Codes shoppers type in the cart for a share off, with how often each was used. */
export function Coupons() {
  useTitle('Coupons');
  const { data: coupons, error, reload } = useLoad(() => api.coupons(), []);
  const [editing, setEditing] = useState<CouponUse | null>(null);
  // A new key empties the form after each save.
  const [round, setRound] = useState(0);
  const [problem, setProblem] = useState<string | null>(null);
  if (error) return <Problem>{error}</Problem>;
  if (!coupons) return <Loading />;

  const edit = (coupon: CouponUse | null) => {
    setEditing(coupon);
    setRound((n) => n + 1);
    setProblem(null);
  };
  const act = async (change: () => Promise<void>) => {
    setProblem(null);
    await change().then(
      () => edit(null),
      (failure: unknown) => setProblem(errorText(failure)),
    );
    reload();
  };

  return (
    <>
      <h1>Coupons</h1>
      <div className="split">
        <div>
          {coupons.length === 0 && <p>There are no coupons yet.</p>}
          <ul className="rows coupons">
            {coupons.map((coupon) => (
              <li key={coupon.code}>
                <div>
                  <strong>{coupon.code}</strong>
                  <span>Used in {counted(coupon.orders, 'order')}</span>
                </div>
                <div>
                  <strong>{coupon.percentOff}% off</strong>
                  <span>{coupon.minSubtotalCents ? `From ${formatMoney(coupon.minSubtotalCents)}` : 'Any order'}</span>
                </div>
                <div className="buttons">
                  <button type="button" className="quiet" aria-label={`Change ${coupon.code}`} onClick={() => edit(coupon)}>
                    Change
                  </button>
                  <ConfirmButton
                    label="Delete"
                    confirm="Delete coupon"
                    about={coupon.code}
                    onConfirm={() => act(() => api.deleteCoupon(coupon.code))}
                  />
                </div>
              </li>
            ))}
          </ul>
        </div>
        <aside className="panel">
          <h2>{editing ? `Change ${editing.code}` : 'Add a coupon'}</h2>
          <form
            key={round}
            onSubmit={(event) => {
              event.preventDefault();
              const form = new FormData(event.currentTarget);
              const code = editing?.code ?? String(form.get('code') ?? '').trim().toUpperCase();
              if (!editing && coupons.some((coupon) => coupon.code === code))
                return setProblem(`${code} already exists. Use Change next to it.`);
              void act(() =>
                api.saveCoupon({
                  code,
                  percentOff: Number(form.get('percent')),
                  minSubtotalCents: Math.round(Number(form.get('min')) * 100),
                }),
              );
            }}
          >
            {!editing && (
              <Field label="Code" hint="3 to 20 letters and numbers. Shoppers type this in the cart.">
                {(id) => <input id={id} name="code" required autoCapitalize="characters" autoComplete="off" />}
              </Field>
            )}
            <Field label="Percent off">
              {(id) => (
                <input
                  id={id}
                  name="percent"
                  type="number"
                  min={1}
                  max={100}
                  step={1}
                  required
                  defaultValue={editing?.percentOff}
                />
              )}
            </Field>
            <Field label="Smallest order, in taka" hint="Use 0 for any order.">
              {(id) => (
                <input
                  id={id}
                  name="min"
                  type="number"
                  min={0}
                  step="0.01"
                  required
                  defaultValue={(editing?.minSubtotalCents ?? 0) / 100}
                />
              )}
            </Field>
            <Problem>{problem}</Problem>
            <div className="buttons">
              <button>{editing ? 'Save' : 'Add coupon'}</button>
              {editing && (
                <button type="button" className="quiet" onClick={() => edit(null)}>
                  Do not change
                </button>
              )}
            </div>
          </form>
        </aside>
      </div>
    </>
  );
}
