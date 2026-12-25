import { useId, useState, type ReactNode } from 'react';
import { api } from '../api';

// Small pieces many pages share.

/** A square product picture, 800px, on a light tile. */
export const Picture = ({ path, alt = '' }: { path: string; alt?: string }) => (
  <img src={api.fileUrl(path)} alt={alt} width={800} height={800} loading="lazy" decoding="async" />
);

export const Thumb = ({ path }: { path: string }) => (
  <span className="thumb tile">
    <Picture path={path} />
  </span>
);

/** A labelled control. The child gets the id to put on the input. */
export function Field({ label, hint, children }: { label: string; hint?: string; children: (id: string) => ReactNode }) {
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {children(id)}
      {hint && <small>{hint}</small>}
    </div>
  );
}

/** A failure to show, read out by screen readers. Shows nothing when there is none. */
export const Problem = ({ children }: { children: ReactNode }) =>
  children ? (
    <p className="problem" role="alert">
      {children}
    </p>
  ) : null;

/** A page with nothing to show, such as an empty cart or an address that is not there. */
export function EmptyPanel({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <section className="panel empty deep">
      <h1>{title}</h1>
      {children}
    </section>
  );
}

export const Loading = () => (
  <p className="loading" role="status">
    Loading
  </p>
);

export function Stepper({
  qty,
  max,
  onChange,
  label,
}: {
  qty: number;
  max: number;
  onChange: (qty: number) => void;
  label: string;
}) {
  return (
    <div className="stepper" role="group" aria-label={`Quantity of ${label}`}>
      <button type="button" aria-label="One less" disabled={qty <= 1} onClick={() => onChange(qty - 1)}>
        −
      </button>
      <output>{qty}</output>
      <button type="button" aria-label="One more" disabled={qty >= max} onClick={() => onChange(qty + 1)}>
        +
      </button>
    </div>
  );
}

/**
 * A button that asks once more before something that cannot be undone. In a list of such buttons, `about` names the
 * thing each one acts on, for screen readers.
 */
export function ConfirmButton({
  label,
  confirm,
  onConfirm,
  disabled,
  about,
}: {
  label: string;
  confirm: string;
  onConfirm: () => void;
  disabled?: boolean;
  about?: string;
}) {
  const [asking, setAsking] = useState(false);
  if (!asking)
    return (
      <button
        type="button"
        className="quiet"
        aria-label={about ? `${label} ${about}` : undefined}
        disabled={disabled}
        onClick={() => setAsking(true)}
      >
        {label}
      </button>
    );
  return (
    <span className="confirm">
      <button
        type="button"
        className="danger"
        autoFocus
        onClick={() => {
          setAsking(false);
          onConfirm();
        }}
      >
        {confirm}
      </button>
      <button type="button" className="quiet" onClick={() => setAsking(false)}>
        Keep it
      </button>
    </span>
  );
}
