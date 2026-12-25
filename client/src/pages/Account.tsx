import { useState } from 'react';
import { Link } from 'react-router';
import { formatMoney } from '../../../core/config';
import { ShopError } from '../../../core/errors';
import { STATUS_NAMES } from '../../../core/orderStatus';
import type { User } from '../../../core/types';
import { api, DEMO } from '../api';
import type { CaptchaAnswer } from '../api/types';
import { Captcha } from '../components/Captcha';
import { PasswordPanel, PASSWORD_HINT } from '../components/PasswordPanel';
import { Field, Loading, Problem } from '../components/Pieces';
import { formatWhen } from '../names';
import { errorText, useLoad } from '../state/load';
import { useSession } from '../state/session';
import { useTitle } from '../state/shop';

/** The demo has no real accounts, so its sign-in lets the visitor be the sample customer or the sample staff member. */
function DemoAccounts() {
  const { setUser } = useSession();
  const pick = (email: string) => () => api.login({ email, password: 'demo' }, null).then(setUser);
  return (
    <section className="panel empty deep">
      <h1>Choose a demo account</h1>
      <p>The real shop has email and password accounts. Here you can step into either role.</p>
      <div className="buttons">
        <button type="button" onClick={pick('customer@demo.example')}>
          Continue as customer
        </button>
        <button type="button" onClick={pick('admin@demo.example')}>
          Continue as admin
        </button>
      </div>
    </section>
  );
}

/**
 * Signing in, or making an account. A new account always does the robot check; signing in asks for it only after wrong
 * passwords, and for the code from an authenticator app when the account has two-step sign-in. The server decides both.
 * The staff area shows it too, with its own first line. The demo offers its two sample accounts instead.
 */
export function SignIn({ intro = 'Sign in to see your orders.' }: { intro?: string }) {
  const { setUser } = useSession();
  const [making, setMaking] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [need, setNeed] = useState({ captcha: false, code: false });
  const [answer, setAnswer] = useState<CaptchaAnswer>(null);
  const [round, setRound] = useState(0);
  const robotCheck = making || need.captcha;
  if (DEMO) return <DemoAccounts />;

  return (
    <section className="panel empty deep">
      <form
        className="narrow"
        onSubmit={async (event) => {
          event.preventDefault();
          const form = new FormData(event.currentTarget);
          const field = (name: string) => String(form.get(name) ?? '');
          setBusy(true);
          setError(null);
          try {
            setUser(
              making
                ? await api.register({ name: field('name'), email: field('email'), password: field('password') }, answer)
                : await api.login(
                    { email: field('email'), password: field('password'), code: need.code ? field('code') : undefined },
                    robotCheck ? answer : null,
                  ),
            );
          } catch (failure) {
            setError(errorText(failure));
            const asked = failure instanceof ShopError ? failure.need : undefined;
            if (asked) setNeed((now) => ({ ...now, [asked]: true }));
            // An answer works once, so a new try needs a new check.
            if (robotCheck) setRound((n) => n + 1);
            setBusy(false);
          }
        }}
      >
        <h1>{making ? 'Make an account' : 'Sign in'}</h1>
        <p>
          {making ? 'An account keeps your orders in one place. You can also check out without one.' : intro}
        </p>
        {making && <Field label="Name">{(id) => <input id={id} name="name" autoComplete="name" required />}</Field>}
        <Field label="Email">
          {(id) => <input id={id} name="email" type="email" autoComplete="email" required />}
        </Field>
        <Field label="Password" hint={making ? PASSWORD_HINT : undefined}>
          {(id) => (
            <input
              id={id}
              name="password"
              type="password"
              autoComplete={making ? 'new-password' : 'current-password'}
              minLength={making ? 10 : undefined}
              required
            />
          )}
        </Field>
        {!making && need.code && (
          <Field label="Code from your authenticator app" hint="The 6 digits it shows now.">
            {(id) => (
              <input
                id={id}
                name="code"
                inputMode="numeric"
                autoComplete="one-time-code"
                pattern="[0-9]{6}"
                maxLength={6}
                required
                autoFocus
              />
            )}
          </Field>
        )}
        {robotCheck && (
          <Captcha key={`${making}-${round}`} purpose={making ? 'register' : 'sign-in'} onAnswer={setAnswer} />
        )}
        <Problem>{error}</Problem>
        <button disabled={busy}>{making ? 'Make my account' : 'Sign in'}</button>
        <button
          type="button"
          className="quiet"
          onClick={() => {
            setMaking(!making);
            setError(null);
          }}
        >
          {making ? 'I have an account' : 'Make an account'}
        </button>
      </form>
    </section>
  );
}

function MyOrders({ user }: { user: User }) {
  const { setUser } = useSession();
  const { data: orders, error } = useLoad(() => api.myOrders(), [user.id]);
  return (
    <>
      <div className="title-row">
        <h1>Your orders</h1>
        <button type="button" className="quiet" onClick={() => api.logout().then(() => setUser(null))}>
          Sign out {user.name}
        </button>
      </div>
      <Problem>{error}</Problem>
      {!orders && !error && <Loading />}
      {orders?.length === 0 && (
        <section className="panel empty deep">
          <h2>No orders yet</h2>
          <p>Orders you place while signed in are kept here.</p>
          <Link className="button" to="/shop">
            Shop everything
          </Link>
        </section>
      )}
      <div className="order-grid">
        {orders?.map((order) => (
          <Link key={order.id} to={`/order/${order.token}`} className="panel">
            <strong>{order.number}</strong>
            <span>{STATUS_NAMES[order.status]}</span>
            <span>{formatWhen(order.createdAt)}</span>
            <b>{formatMoney(order.totalCents)}</b>
          </Link>
        ))}
      </div>
      <PasswordPanel />
    </>
  );
}

export function Account() {
  useTitle('Your account');
  const { user, ready } = useSession();
  if (!ready) return <Loading />;
  return user ? <MyOrders user={user} /> : <SignIn />;
}
