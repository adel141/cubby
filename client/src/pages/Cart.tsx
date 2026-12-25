import { useState } from 'react';
import { Link } from 'react-router';
import { formatMoney } from '../../../core/config';
import { EmptyPanel, Loading, Problem, Stepper, Thumb } from '../components/Pieces';
import { Totals } from '../components/Totals';
import { useCart, useQuote } from '../state/cart';
import { useShop, useTitle } from '../state/shop';

/** The cart, priced by the shop. Problems, such as a colour that sold out, stop the checkout and say why. */
export function Cart() {
  useTitle('Your cart');
  const cart = useCart();
  const { shop } = useShop();
  const { data: quote, error } = useQuote();
  const [code, setCode] = useState('');

  if (cart.items.length === 0)
    return (
      <EmptyPanel title="Your cart is empty">
        <p>Anything you add will wait here.</p>
        <Link className="button" to="/shop">
          Shop everything
        </Link>
      </EmptyPanel>
    );
  if (error) return <Problem>{error}</Problem>;
  if (!quote) return <Loading />;

  const gone = cart.items.filter((item) => !quote.lines.some((line) => line.variantId === item.variantId));

  return (
    <>
      <h1>Your cart</h1>
      <div className="split">
        <ul className="lines">
          {quote.lines.map((line) => (
            <li key={line.variantId}>
              <Thumb path={line.image} />
              <div>
                <Link to={`/product/${line.productSlug}`}>{line.name}</Link>
                <span>
                  {line.variantName}, {formatMoney(line.unitCents)} each
                </span>
              </div>
              <Stepper
                qty={line.qty}
                max={Math.min(line.stock, shop.maxQtyPerLine)}
                label={line.name}
                onChange={(qty) => cart.setQty(line.variantId, qty)}
              />
              <b>{formatMoney(line.lineCents)}</b>
              <button
                type="button"
                className="quiet"
                aria-label={`Remove ${line.name}`}
                onClick={() => cart.setQty(line.variantId, 0)}
              >
                Remove
              </button>
            </li>
          ))}
        </ul>
        <aside className="panel">
          {quote.problems.map((problem) => (
            <Problem key={problem}>{problem}</Problem>
          ))}
          {gone.length > 0 && (
            <button type="button" className="quiet" onClick={() => gone.forEach((item) => cart.setQty(item.variantId, 0))}>
              Clear items no longer sold
            </button>
          )}
          <form
            className="coupon"
            onSubmit={(event) => {
              event.preventDefault();
              cart.setCoupon(code.trim() || null);
            }}
          >
            <input
              id="coupon"
              aria-label="Discount code"
              placeholder="Discount code"
              value={code}
              onChange={(event) => setCode(event.target.value)}
            />
            <button className="quiet">Apply</button>
          </form>
          {quote.couponMessage && <p role="status">{quote.couponMessage}</p>}
          <Totals quote={quote} estimate />
          {quote.problems.length === 0 ? (
            <Link className="button" to="/checkout">
              Check out
            </Link>
          ) : (
            <button type="button" disabled>
              Fix the cart to check out
            </button>
          )}
        </aside>
      </div>
    </>
  );
}
