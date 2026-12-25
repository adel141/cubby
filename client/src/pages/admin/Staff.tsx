import { useState } from 'react';
import { api } from '../../api';
import { ConfirmButton, Field, Loading, Problem } from '../../components/Pieces';
import { errorText, useLoad } from '../../state/load';
import { useSession } from '../../state/session';
import { useTitle } from '../../state/shop';

/**
 * Who can open the staff area. Adding someone always makes a new account and asks for your own password; a customer
 * is never turned into staff, as anyone can register with an email that is not theirs. Nobody can remove themselves,
 * so one staff member always remains.
 */
export function Staff() {
  useTitle('Staff');
  const { user } = useSession();
  const { data: staff, error, reload } = useLoad(() => api.staff(), []);
  const [problem, setProblem] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  if (error) return <Problem>{error}</Problem>;
  if (!staff) return <Loading />;

  /** Runs a change, then shows what it says happened, or why it failed. */
  const act = async (change: () => Promise<string>) => {
    setBusy(true);
    setProblem(null);
    setMessage(null);
    await change().then(setMessage, (failure: unknown) => setProblem(errorText(failure)));
    setBusy(false);
    reload();
  };

  return (
    <>
      <h1>Staff</h1>
      <Problem>{problem}</Problem>
      <p role="status">{message}</p>
      <div className="split">
        <ul className="rows staff">
          {staff.map((member) => (
            <li key={member.id}>
              <div>
                <strong>
                  {member.name}
                  {member.id === user?.id && ' (you)'}
                </strong>
                <span>{member.email}</span>
              </div>
              <span>Two-step sign-in is {member.twoStep ? 'on' : 'off'}</span>
              <div className="buttons">
                {member.id !== user?.id && (
                  <ConfirmButton
                    label="Remove"
                    confirm="Yes, remove"
                    about={member.name}
                    disabled={busy}
                    onConfirm={() =>
                      act(async () => {
                        await api.removeStaff(member.id);
                        return `${member.name} is signed out and can no longer open the staff area.`;
                      })
                    }
                  />
                )}
              </div>
            </li>
          ))}
        </ul>
        <aside className="panel">
          <h2>Add a staff member</h2>
          <p>Staff can see and change everything here.</p>
          <form
            onSubmit={(event) => {
              event.preventDefault();
              const form = event.currentTarget;
              const field = (name: string) => String(new FormData(form).get(name) ?? '');
              void act(async () => {
                const added = await api.addStaff({
                  name: field('name'),
                  email: field('email'),
                  password: field('password'),
                  current: field('current'),
                });
                form.reset();
                return `${added.name} can sign in now. Give them the password yourself, and ask them to change it on the Security page.`;
              });
            }}
          >
            <Field label="Name">{(id) => <input id={id} name="name" required autoComplete="off" />}</Field>
            <Field label="Email">
              {(id) => <input id={id} name="email" type="email" required autoComplete="off" />}
            </Field>
            <Field label="A first password for them" hint="At least 10 characters.">
              {(id) => (
                <input id={id} name="password" type="password" minLength={10} required autoComplete="new-password" />
              )}
            </Field>
            <Field label="Your own password" hint="To make sure it is you.">
              {(id) => <input id={id} name="current" type="password" required autoComplete="current-password" />}
            </Field>
            <button disabled={busy}>Add staff</button>
          </form>
        </aside>
      </div>
    </>
  );
}
