import { useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { formatMoney } from '../../../../core/config';
import { CATEGORIES, type Product } from '../../../../core/types';
import { api } from '../../api';
import { Loading, Problem, Thumb } from '../../components/Pieces';
import { CATEGORY_NAMES } from '../../names';
import { useLoad } from '../../state/load';
import { useShop, useTitle } from '../../state/shop';

/** Every product, hidden ones too, with the stock of each colour. Colours that are low on stock are marked. */
export function Products() {
  useTitle('Products');
  const { lowStockFrom } = useShop().shop;
  const [params, setParams] = useSearchParams();
  const [words, setWords] = useState('');
  const { data: products, error } = useLoad(() => api.allProducts(), []);
  if (error) return <Problem>{error}</Problem>;
  if (!products) return <Loading />;

  const shows: Record<string, [string, (product: Product) => boolean]> = {
    all: ['All products', () => true],
    low: ['Low stock', (product) => product.active && product.variants.some((variant) => variant.stock <= lowStockFrom)],
    hidden: ['Hidden', (product) => !product.active],
    ...Object.fromEntries(
      CATEGORIES.map((category) => [
        category,
        [CATEGORY_NAMES[category], (product: Product) => product.category === category] as const,
      ]),
    ),
  };
  const asked = params.get('show') ?? '';
  const show = Object.hasOwn(shows, asked) ? asked : 'all';
  const [, fits] = shows[show];
  const wanted = words.toLowerCase().split(/\s+/).filter(Boolean);
  const found = products.filter((product) => {
    const text = [product.name, product.category, ...product.variants.map((variant) => variant.name)].join(' ').toLowerCase();
    return fits(product) && wanted.every((word) => text.includes(word));
  });

  return (
    <>
      <div className="title-row">
        <h1>Products</h1>
        <Link className="button" to="/admin/products/new">
          Add a product
        </Link>
      </div>
      <div className="filters">
        <input
          className="find"
          type="search"
          aria-label="Search products"
          placeholder="Name or colour"
          value={words}
          onChange={(event) => setWords(event.target.value)}
        />
        <select
          aria-label="Show"
          value={show}
          onChange={(event) => setParams(event.target.value === 'all' ? {} : { show: event.target.value }, { replace: true })}
        >
          {Object.entries(shows).map(([key, [name]]) => (
            <option key={key} value={key}>
              {name}
            </option>
          ))}
        </select>
      </div>
      {found.length === 0 && <p>No products match.</p>}
      <ul className="rows products">
        {found.map((product) => (
          <li key={product.id}>
            <Thumb path={product.variants[0].images[0]} />
            <div>
              <Link to={`/admin/products/${product.id}`}>{product.name}</Link>
              <span>{product.active ? 'On sale' : 'Hidden'}</span>
            </div>
            <strong>{formatMoney(product.priceCents)}</strong>
            <span>
              {product.variants.map((variant, n) => (
                <span key={variant.id}>
                  {n > 0 && ', '}
                  {variant.stock <= lowStockFrom ? (
                    <mark>
                      {variant.name} {variant.stock}
                    </mark>
                  ) : (
                    `${variant.name} ${variant.stock}`
                  )}
                </span>
              ))}
            </span>
          </li>
        ))}
      </ul>
    </>
  );
}
