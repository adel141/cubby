import { useState, type FormEvent } from 'react';
import { METHOD_NAMES, PAYMENT_METHODS, type ShopSettings } from '../../../../core/types';
import { api } from '../../api';
import { Field, Loading, Problem } from '../../components/Pieces';
import { errorText, useLoad } from '../../state/load';
import { noticeText, useShop, useTitle } from '../../state/shop';

/** An amount in taka, kept in poisha. */
const takaInput = (name: string, cents: number) => (id: string) => (
  <input id={id} name={name} type="number" min={0} max={100_000} step="0.01" required defaultValue={cents / 100} />
);

/**
 * Everything staff may change about the shop, saved together. A new setting needs a field here, a default in
 * core/config.ts and Types.cs, and a check in settingsInput and SettingsInput.
 */
function SettingsForm({ initial }: { initial: ShopSettings }) {
  const { setShop } = useShop();
  const [saved, setSaved] = useState(initial);
  const [open, setOpen] = useState(initial.open);
  const [message, setMessage] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const save = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const text = (name: string) => String(form.get(name) ?? '').trim();
    const cents = (name: string) => Math.round(Number(form.get(name)) * 100);
    setBusy(true);
    setMessage(null);
    setProblem(null);
    try {
      const settings = await api.saveSettings({
        name: text('name'),
        open,
        notice: text('notice'),
        phone: text('phone'),
        email: text('email'),
        insideDhakaCents: cents('inside'),
        outsideDhakaCents: cents('outside'),
        freeFromCents: cents('free'),
        maxQtyPerLine: Number(form.get('max')),
        lowStockFrom: Number(form.get('low')),
        paymentMethods: PAYMENT_METHODS.filter((method) => form.has(method)),
      });
      setSaved(settings);
      setShop(settings);
      setMessage('Saved. The shop uses these settings now.');
    } catch (failure) {
      setProblem(errorText(failure));
    }
    setBusy(false);
  };

  return (
    <form className="settings" onSubmit={save} onChange={() => setMessage(null)}>
      <section className={`panel ${open ? 'deep' : 'bright'}`}>
        <h2>The shop is {open ? 'open' : 'closed'}</h2>
        <p>
          {open
            ? 'People can order.'
            : 'People can look around, but they cannot order. Orders already made go on as normal.'}
        </p>
        <button
          type="button"
          onClick={() => {
            setOpen(!open);
            setMessage(null);
          }}
        >
          {open ? 'Close the shop' : 'Open the shop'}
        </button>
        {open !== saved.open && <p>This counts once you save.</p>}
      </section>
      <section className="panel">
        <h2>Payment methods</h2>
        {PAYMENT_METHODS.map((method) => (
          <label key={method} className="check">
            <input type="checkbox" name={method} defaultChecked={initial.paymentMethods.includes(method)} />{' '}
            {METHOD_NAMES[method]}
          </label>
        ))}
        <p>bKash and Nagad also need their merchant keys on the server before shoppers can use them.</p>
      </section>
      <section className="panel">
        <h2>About the shop</h2>
        <Field label="Shop name">
          {(id) => <input id={id} name="name" maxLength={40} required defaultValue={initial.name} />}
        </Field>
        <Field label="Notice on top of every page" hint="Leave empty to tell about free delivery.">
          {(id) => (
            <input
              id={id}
              name="notice"
              maxLength={160}
              placeholder={noticeText({ ...initial, open: true, notice: '' })}
              defaultValue={initial.notice}
            />
          )}
        </Field>
        <div className="pair">
          <Field label="Phone" hint="Shown at the bottom of every page.">
            {(id) => <input id={id} name="phone" type="tel" maxLength={40} defaultValue={initial.phone} />}
          </Field>
          <Field label="Email" hint="Shown at the bottom too.">
            {(id) => <input id={id} name="email" type="email" defaultValue={initial.email} />}
          </Field>
        </div>
      </section>
      <section className="panel">
        <h2>Delivery, in taka</h2>
        <div className="pair">
          <Field label="In Dhaka">{takaInput('inside', initial.insideDhakaCents)}</Field>
          <Field label="Everywhere else">{takaInput('outside', initial.outsideDhakaCents)}</Field>
        </div>
        <Field label="Free delivery from">{takaInput('free', initial.freeFromCents)}</Field>
        <h2>Limits</h2>
        <div className="pair">
          <Field label="Most of one item in an order">
            {(id) => (
              <input id={id} name="max" type="number" min={1} max={99} required defaultValue={initial.maxQtyPerLine} />
            )}
          </Field>
          <Field label="Stock is low from">
            {(id) => (
              <input id={id} name="low" type="number" min={0} max={1000} required defaultValue={initial.lowStockFrom} />
            )}
          </Field>
        </div>
      </section>
      <div className="save">
        <Problem>{problem}</Problem>
        <button disabled={busy}>{busy ? 'Saving' : 'Save settings'}</button>
        <span role="status">{message}</span>
      </div>
    </form>
  );
}

/** The settings page reads the settings afresh, so it never starts from an old copy. */
export function Settings() {
  useTitle('Shop settings');
  const { data: settings, error } = useLoad(() => api.shop(), []);
  if (error) return <Problem>{error}</Problem>;
  if (!settings) return <Loading />;
  return (
    <>
      <h1>Shop settings</h1>
      <SettingsForm initial={settings} />
    </>
  );
}
