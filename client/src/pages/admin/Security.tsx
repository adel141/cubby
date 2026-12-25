import { useState } from 'react';
import type { SecurityInfo, TwoStepOffer } from '../../../../core/types';
import { api } from '../../api';
import { PasswordPanel } from '../../components/PasswordPanel';
import { Field, Loading, Problem } from '../../components/Pieces';
import { formatWhen } from '../../names';
import { errorText, useLoad } from '../../state/load';
import { useTitle } from '../../state/shop';

/** What the robot check in use does, said plainly. */
const CAPTCHA_WORDS: Record<SecurityInfo['captcha'], string> = {
  box: "The shop uses its own robot check. It makes bots do work, which slows them down, but it does not prove that someone is human. Cloudflare Turnstile is stronger. You can turn it on in the server's settings, though it has not yet been tried with real keys.",
  turnstile: 'Cloudflare Turnstile checks for robots.',
};

/** Two-step sign-in for your own account: turning it on shows a QR code, and a code from the app finishes it. */
function TwoStep({ on, reload }: { on: boolean; reload: () => void }) {
  const [offer, setOffer] = useState<TwoStepOffer | null>(null);
  const [stopping, setStopping] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  const attempt = async (step: () => Promise<void>) => {
    setProblem(null);
    await step().catch((failure: unknown) => setProblem(errorText(failure)));
  };

  return (
    <section className="panel deep">
      <h2>Two-step sign-in is {on ? 'on' : 'off'}</h2>
      <p>
        {on
          ? 'Signing in to your account takes your password and a code from your phone.'
          : "Turn it on, and a stolen password alone cannot open the shop's staff area. You need an authenticator app on your phone, such as Google Authenticator."}
      </p>
      {!on && !offer && (
        <button type="button" onClick={() => attempt(async () => setOffer(await api.startTwoStep()))}>
          Turn on
        </button>
      )}
      {on && !stopping && (
        <button type="button" className="quiet" onClick={() => setStopping(true)}>
          Turn off
        </button>
      )}
      {offer && (
        <div className="scan">
          <img src={offer.picture} alt="QR code for your authenticator app" width={200} height={200} />
          <p>
            Scan this with the app. If you cannot scan it, type this key into the app:{' '}
            <code>{offer.secret.match(/.{1,4}/g)?.join(' ')}</code>
          </p>
        </div>
      )}
      {(offer || stopping) && (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            const code = String(new FormData(event.currentTarget).get('code') ?? '').trim();
            void attempt(async () => {
              await (on ? api.stopTwoStep(code) : api.confirmTwoStep(code));
              setOffer(null);
              setStopping(false);
              reload();
            });
          }}
        >
          <Field label="Code from the app" hint="The 6 digits it shows now.">
            {(id) => (
              <input
                id={id}
                name="code"
                inputMode="numeric"
                autoComplete="one-time-code"
                pattern="[0-9]{6}"
                maxLength={6}
                autoFocus={stopping}
                required
              />
            )}
          </Field>
          <button>{on ? 'Turn off' : 'Finish'}</button>
        </form>
      )}
      <Problem>{problem}</Problem>
    </section>
  );
}

/** Your own sign-in safety, and what happened lately: staff sign-ins and changes, and what the shop stopped. */
export function Security() {
  useTitle('Security');
  const { data: info, error, reload } = useLoad(() => api.security(), []);
  if (error) return <Problem>{error}</Problem>;
  if (!info) return <Loading />;
  return (
    <>
      <h1>Security</h1>
      <div className="safety">
        <TwoStep on={info.twoStep} reload={reload} />
        <PasswordPanel />
      </div>
      <h2>What happened lately</h2>
      <p>Staff sign-ins and changes, and what the shop stopped. {CAPTCHA_WORDS[info.captcha]}</p>
      {info.events.length === 0 && <p>Nothing yet.</p>}
      <ul className="rows events">
        {info.events.map((entry, n) => (
          <li key={n}>
            <strong>{entry.kind.charAt(0).toUpperCase() + entry.kind.slice(1)}</strong>
            <span>{entry.detail}</span>
            <span>{[entry.email, entry.ip].filter(Boolean).join(', from ')}</span>
            <span>{formatWhen(entry.at)}</span>
          </li>
        ))}
      </ul>
    </>
  );
}
