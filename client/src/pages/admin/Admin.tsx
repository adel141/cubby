import { NavLink, Outlet } from 'react-router';
import { DEMO } from '../../api';
import { EmptyPanel, Loading } from '../../components/Pieces';
import { useSession } from '../../state/session';
import { useTitle } from '../../state/shop';
import { SignIn } from '../Account';

/** The staff area's menu, in two groups. */
const MENU: Record<string, Record<string, string>> = {
  Shop: {
    '/admin': 'Dashboard',
    '/admin/orders': 'Orders',
    '/admin/products': 'Products',
    '/admin/customers': 'Customers',
  },
  'Control panel': {
    '/admin/settings': 'Shop settings',
    '/admin/coupons': 'Coupons',
    '/admin/staff': 'Staff',
    '/admin/security': 'Security',
  },
};

function StaffSignIn() {
  useTitle('Sign in');
  return <SignIn intro="Sign in with your staff account." />;
}

function StaffOnly() {
  useTitle('Staff only');
  return (
    <EmptyPanel title="Staff only">
      <p>Your account cannot open this page.</p>
    </EmptyPanel>
  );
}

/**
 * The staff area, with its menu beside each page. This only decides what to show: every call under /api/admin checks
 * on the server that a staff member is signed in, before it reads anything.
 */
export function AdminArea() {
  const { user, ready } = useSession();
  if (!ready) return <Loading />;
  if (!user) return <StaffSignIn />;
  if (user.role !== 'admin') return <StaffOnly />;
  return (
    <div className="admin">
      <nav className="deep" aria-label="Admin">
        {Object.entries(MENU).map(([group, links]) => (
          <div key={group}>
            <h2>{group}</h2>
            {Object.entries(links).map(([to, name]) => (
              <NavLink key={to} to={to} end={to === '/admin'}>
                {name}
              </NavLink>
            ))}
          </div>
        ))}
      </nav>
      <div>
        {DEMO && (
          <p className="sample">The orders and customers here are made-up samples. Changes last until you reload.</p>
        )}
        <Outlet />
      </div>
    </div>
  );
}
