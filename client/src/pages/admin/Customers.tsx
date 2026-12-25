import { useState } from 'react';
import { Link } from 'react-router';
import { formatMoney } from '../../../../core/config';
import { api } from '../../api';
import { Loading, Problem } from '../../components/Pieces';
import { counted, formatWhen } from '../../names';
import { useLoad } from '../../state/load';
import { useTitle } from '../../state/shop';

/** How many people show at first, and how many more each press of Show more adds. */
const STEP = 50;

/** Everyone who ordered or made an account, with what they spent. Their orders are one link away. */
export function Customers() {
  useTitle('Customers');
  const [words, setWords] = useState('');
  const [shown, setShown] = useState(STEP);
  const { data: people, error } = useLoad(() => api.customers(), []);
  if (error) return <Problem>{error}</Problem>;
  if (!people) return <Loading />;

  const wanted = words.toLowerCase().split(/\s+/).filter(Boolean);
  const found = people.filter((person) =>
    wanted.every((word) => `${person.name} ${person.email} ${person.phone ?? ''}`.toLowerCase().includes(word)),
  );

  return (
    <>
      <div className="title-row">
        <h1>Customers</h1>
        <p role="status">{counted(found.length, 'person', 'people')}</p>
      </div>
      <div className="filters">
        <input
          className="find"
          type="search"
          aria-label="Search customers"
          placeholder="Name, email or phone"
          value={words}
          onChange={(event) => setWords(event.target.value)}
        />
      </div>
      {found.length === 0 && (
        <p>{people.length ? 'Nobody matches.' : 'People appear here once they order or make an account.'}</p>
      )}
      <ul className="rows people">
        {found.slice(0, shown).map((person) => (
          <li key={person.email}>
            <div>
              <strong>{person.name}</strong>
              <span>{person.hasAccount ? 'Has an account' : 'Guest'}</span>
            </div>
            <div>
              <span>{person.email}</span>
              <span>{person.phone}</span>
            </div>
            <div>
              <Link to={`/admin/orders?q=${encodeURIComponent(person.email)}`}>{counted(person.orders, 'order')}</Link>
              <span>{person.lastOrderAt ? `Last on ${formatWhen(person.lastOrderAt)}` : 'Has not ordered yet'}</span>
            </div>
            <strong>{formatMoney(person.spentCents)}</strong>
          </li>
        ))}
      </ul>
      {found.length > shown && (
        <div className="pager">
          <button type="button" className="quiet" onClick={() => setShown(shown + STEP)}>
            Show more
          </button>
        </div>
      )}
    </>
  );
}
