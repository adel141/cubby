import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router';
import { formatMoney } from '../../../core/config';
import type { Product } from '../../../core/types';
import { useCart } from '../state/cart';
import { CardModel } from './Model3D';
import { Picture } from './Pieces';

/**
 * A product in a grid: its first colour in stock, in 3D when it has a model, the price, its colours, and a button
 * that adds one to the cart.
 */
export function ProductCard({ product }: { product: Product }) {
  const cart = useCart();
  const [added, setAdded] = useState(false);
  const timer = useRef(0);
  useEffect(() => () => clearTimeout(timer.current), []);
  const inStock = product.variants.find((variant) => variant.stock > 0);
  const shown = inStock ?? product.variants[0];

  return (
    <article className="card">
      <Link to={`/product/${product.slug}`} className="tile">
        <Picture path={shown.images[0]} />
        {product.model && <CardModel path={product.model} colour={shown.name} />}
        {!inStock && <span className="flag">Sold out</span>}
      </Link>
      <div className="card-text">
        <h3>
          <Link to={`/product/${product.slug}`}>{product.name}</Link>
        </h3>
        <p className="money">{formatMoney(product.priceCents)}</p>
        <p className="dots">
          {product.variants.map((variant) => (
            <i key={variant.id} style={{ background: variant.color }} className={variant.color === shown.color ? 'on' : ''} />
          ))}
          <span>{product.variants.length === 1 ? shown.name : `${product.variants.length} colours`}</span>
        </p>
        <button
          type="button"
          disabled={!inStock}
          aria-label={`Add ${product.name} in ${shown.name} to cart`}
          onClick={() => {
            if (!inStock) return;
            cart.add(inStock.id, 1);
            setAdded(true);
            clearTimeout(timer.current);
            timer.current = window.setTimeout(() => setAdded(false), 1800);
          }}
        >
          {added ? 'Added' : 'Add to cart'}
        </button>
      </div>
    </article>
  );
}
