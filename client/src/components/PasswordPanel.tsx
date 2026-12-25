import { useState } from 'react';
import { api } from '../api';
import { errorText } from '../state/load';
import { Field, Problem } from './Pieces';

export const PASSWORD_HINT = 'At least 10 characters. Three or four unrelated words make a good one.';

/** Changing your own password. The server signs out every other browser. */
export function PasswordPanel() {
  const [open, setOpen] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [changed, setChanged] = useState(false);

  return (
    <section className="panel password">
      <h2>Password</h2>
      {changed && <p role="status">Your password is changed. Other browsers are signed out.</p>}
      {!open && (
        <button
          type="button"
          className="quiet"
          onClick={() => {
            setOpen(true);
            setChanged(false);
          }}
        >
          Change password
        </button>
      )}
      {open && (
        <form
          onSubmit={async (event) => {
            event.preventDefault();
            const form = new FormData(event.currentTarget);
            setError(null);
            try {
              await api.changePassword(String(form.get('current')), String(form.get('next')));
              setChanged(true);
              setOpen(false);
            } catch (failure) {
              setError(errorText(failure));
            }
          }}
        >
          <Field label="Current password">
            {(id) => (
              <input id={id} name="current" type="password" autoComplete="current-password" autoFocus required />
            )}
          </Field>
          <Field label="New password" hint={PASSWORD_HINT}>
            {(id) => <input id={id} name="next" type="password" autoComplete="new-password" minLength={10} required />}
          </Field>
          <Problem>{error}</Problem>
          <div className="buttons">
            <button>Change password</button>
            <button type="button" className="quiet" onClick={() => setOpen(false)}>
              Keep it
            </button>
          </div>
        </form>
      )}
    </section>
  );
}
