import { useEffect, useRef, useState } from 'react';
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router';
import { formatMoney } from '../../../core/config';
import { CATEGORIES } from '../../../core/types';
import { api, DEMO } from '../api';
import { CATEGORY_NAMES } from '../names';
import { hideSplash } from '../splash';
import { useCart } from '../state/cart';
import { switchLamp, useLamp } from '../state/lamp';
import { useLoad } from '../state/load';
import { useSession } from '../state/session';
import { noticeText, useShop } from '../state/shop';
import { Badge } from './Payment';

/** The notice, the header with search, the lamp and the cart, the page, and the footer. */
export function Layout() {
  const { count } = useCart();
  const { user } = useSession();
  const { shop } = useShop();
  const lampOn = useLamp();
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const { data: methods } = useLoad(() => api.paymentMethods(), [shop]);
  const [search, setSearch] = useState('');
  const main = useRef<HTMLElement>(null);
  const firstPage = useRef(true);

  // A new page starts at the top, and keyboard and screen reader users start at its content.
  useEffect(() => {
    if (firstPage.current) {
      firstPage.current = false;
      return;
    }
    window.scrollTo(0, 0);
    main.current?.focus({ preventScroll: true });
  }, [pathname]);

  // The home page takes the loading page away itself, once its view is ready.
  useEffect(() => {
    if (pathname !== '/') hideSplash();
  }, [pathname]);

  return (
    <>
      <a className="skip" href="#main">
        Skip to content
      </a>
      <p className="notice bright">{noticeText(shop)}</p>
      <header className="top">
        <Link to="/" className="logo">
          {shop.name}
        </Link>
        <nav aria-label="Main">
          <NavLink to="/shop">Shop</NavLink>
          <NavLink to="/account">{user ? 'Your orders' : 'Sign in'}</NavLink>
          {user?.role === 'admin' && <NavLink to="/admin">Admin</NavLink>}
        </nav>
        <form
          role="search"
          onSubmit={(event) => {
            event.preventDefault();
            const words = search.trim();
            void navigate(words ? `/shop?q=${encodeURIComponent(words)}` : '/shop');
          }}
        >
          <input
            id="site-search"
            type="search"
            aria-label="Search products"
            placeholder="Search products"
            value={search}
            onChange={(event) => setSearch(event.target.value)}
          />
        </form>
        <div className="top-end">
          <button type="button" className="mode-switch" role="switch" aria-checked={!lampOn} onClick={switchLamp}>
            Dark mode <i />
          </button>
          <Link to="/cart" className="cart-link">
            Cart <b>{count}</b>
          </Link>
        </div>
      </header>
      <main id="main" ref={main} tabIndex={-1}>
        <Outlet />
      </main>
      <footer className="deep">
        <div>
          <h2>{shop.name}</h2>
          <p>Furniture, lighting and good small things for the home.</p>
          {DEMO ? (
            <p>This is a demo. Products are samples and payments are pretend.</p>
          ) : (
            methods?.some((option) => option.test) && <p>Payments here are pretend, so no money moves.</p>
          )}
          {shop.phone && <a href={`tel:${shop.phone.replace(/[^+\d]/g, '')}`}>{shop.phone}</a>}
          {shop.email && <a href={`mailto:${shop.email}`}>{shop.email}</a>}
        </div>
        <div>
          <h3>Shop</h3>
          {CATEGORIES.map((category) => (
            <Link key={category} to={`/shop?category=${category}`}>
              {CATEGORY_NAMES[category]}
            </Link>
          ))}
        </div>
        <div>
          <h3>Delivery</h3>
          <p>
            {formatMoney(shop.insideDhakaCents)} in Dhaka
            <br />
            {formatMoney(shop.outsideDhakaCents)} everywhere else
            <br />
            Free from {formatMoney(shop.freeFromCents)}
          </p>
        </div>
        <div>
          <h3>Pay with</h3>
          <p className="badges">
            {methods?.map((option) => (
              <Badge key={option.method} method={option.method} />
            ))}
          </p>
          <Link to="/credits">Picture and 3D credits</Link>
        </div>
      </footer>
    </>
  );
}
