import { useSearchParams } from 'react-router';
import { SORTS, type Sort } from '../../../core/schemas';
import { CATEGORIES } from '../../../core/types';
import { api } from '../api';
import { Loading, Problem } from '../components/Pieces';
import { ProductCard } from '../components/ProductCard';
import { CATEGORY_NAMES, SORT_NAMES } from '../names';
import { useLoad } from '../state/load';
import { useTitle } from '../state/shop';

/** Everything, with search, a category, in-stock only and an order, all kept in the address. */
export function Shop() {
  const [params, setParams] = useSearchParams();
  const search = params.get('q') ?? '';
  const category = CATEGORIES.find((name) => name === params.get('category'));
  const asked = params.get('sort') ?? '';
  const sort: Sort = SORTS.find((name) => name === asked) ?? 'featured';
  const inStock = params.get('stock') === '1';
  const title = search ? `Results for “${search}”` : category ? CATEGORY_NAMES[category] : 'Everything';
  useTitle(title);

  const { data: products, error } = useLoad(
    () => api.products({ search, category, sort, inStock }),
    [search, category, sort, inStock],
  );
  const choose = (key: string, value: string) =>
    setParams(
      (now) => {
        if (value) now.set(key, value);
        else now.delete(key);
        return now;
      },
      { replace: true },
    );

  return (
    <>
      <div className="title-row">
        <h1>{title}</h1>
        {products && (
          <p role="status">
            {products.length} {products.length === 1 ? 'product' : 'products'}
          </p>
        )}
      </div>
      <div className="filters">
        <div className="chips" role="group" aria-label="Category">
          <button type="button" aria-pressed={!category} onClick={() => choose('category', '')}>
            All
          </button>
          {CATEGORIES.map((name) => (
            <button key={name} type="button" aria-pressed={category === name} onClick={() => choose('category', name)}>
              {CATEGORY_NAMES[name]}
            </button>
          ))}
        </div>
        <label className="check">
          <input
            id="in-stock"
            type="checkbox"
            checked={inStock}
            onChange={(event) => choose('stock', event.target.checked ? '1' : '')}
          />
          In stock only
        </label>
        <select id="sort" aria-label="Sort by" value={sort} onChange={(event) => choose('sort', event.target.value)}>
          {SORTS.map((name) => (
            <option key={name} value={name}>
              {SORT_NAMES[name]}
            </option>
          ))}
        </select>
      </div>
      <Problem>{error}</Problem>
      {!products && !error && <Loading />}
      {products?.length === 0 && (
        <section className="panel empty">
          <h2>Nothing matches</h2>
          <p>Try a shorter word or clear the filters.</p>
          <button type="button" onClick={() => setParams({})}>
            Show everything
          </button>
        </section>
      )}
      <div className="grid">
        {products?.map((product) => (
          <ProductCard key={product.id} product={product} />
        ))}
      </div>
    </>
  );
}
