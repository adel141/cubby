import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { CATEGORIES, type Category, type ProductInput } from '../../../../core/types';
import { api } from '../../api';
import { Model3D } from '../../components/Model3D';
import { EmptyPanel, Field, Loading, Picture, Problem } from '../../components/Pieces';
import { CATEGORY_NAMES } from '../../names';
import { errorText, useLoad } from '../../state/load';
import { useTitle } from '../../state/shop';

type VariantInput = ProductInput['variants'][number];

/** A new product starts on sale, with one colour that still needs a name, pictures and stock. */
const NEW_PRODUCT: ProductInput = {
  slug: '',
  name: '',
  category: 'home',
  description: '',
  details: [],
  priceCents: 0,
  featured: false,
  active: true,
  model: null,
  variants: [{ name: '', color: '#0b4d3b', stock: 0, images: [] }],
};

const NEW_COLOUR: VariantInput = { name: '', color: '#ffb0c4', stock: 0, images: [] };

/** A web address made from the name: small letters, numbers and dashes, as the server accepts. */
const slugify = (name: string) =>
  name
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-|-$/g, '')
    .slice(0, 80)
    .replace(/-$/, '');

/**
 * Adding or changing a product: its words, price, colours with their pictures and stock, and its 3D model. Pictures
 * and models upload at once; nothing about the product changes until it is saved. The server checks everything again.
 */
function ProductEditor({ initial }: { initial: ProductInput }) {
  const navigate = useNavigate();
  const [product, setProduct] = useState(initial);
  const [price, setPrice] = useState(initial.id ? (initial.priceCents / 100).toFixed(2) : '');
  const [details, setDetails] = useState(initial.details.join('\n'));
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const first = product.variants[0];

  const change = (part: Partial<ProductInput>) => setProduct((now) => ({ ...now, ...part }));
  const changeColour = (index: number, part: Partial<VariantInput>) =>
    setProduct((now) => ({
      ...now,
      variants: now.variants.map((variant, n) => (n === index ? { ...variant, ...part } : variant)),
    }));

  /** Uploads files one after another, and gives back their addresses. */
  const upload = async (files: File[]) => {
    setBusy(true);
    setProblem(null);
    try {
      const paths: string[] = [];
      for (const file of files) paths.push(await api.uploadFile(file));
      return paths;
    } catch (failure) {
      setProblem(errorText(failure));
      return [];
    } finally {
      setBusy(false);
    }
  };

  const addPictures = async (index: number, files: File[]) => {
    if (!files.length) return;
    const paths = await upload(files);
    if (paths.length)
      setProduct((now) => ({
        ...now,
        variants: now.variants.map((variant, n) =>
          n === index ? { ...variant, images: [...variant.images, ...paths] } : variant,
        ),
      }));
  };

  const addModel = async (file: File | undefined) => {
    if (!file) return;
    const [path] = await upload([file]);
    if (path) change({ model: path });
  };

  return (
    <form
      className="split"
      onSubmit={async (event) => {
        event.preventDefault();
        setBusy(true);
        setProblem(null);
        try {
          await api.saveProduct({
            ...product,
            slug: product.slug.trim() || slugify(product.name),
            priceCents: Math.round(Number(price) * 100),
            details: details
              .split('\n')
              .map((line) => line.trim())
              .filter(Boolean),
          });
          await navigate('/admin/products');
        } catch (failure) {
          setProblem(errorText(failure));
          setBusy(false);
        }
      }}
    >
      <div className="form">
        <Field label="Name">
          {(id) => <input id={id} required value={product.name} onChange={(event) => change({ name: event.target.value })} />}
        </Field>
        <Field label="Web address" hint="Leave empty to make one from the name.">
          {(id) => (
            <input
              id={id}
              value={product.slug}
              placeholder={slugify(product.name)}
              onChange={(event) => change({ slug: event.target.value })}
            />
          )}
        </Field>
        <Field label="Price">
          {(id) => (
            <input
              id={id}
              required
              type="number"
              min="0.01"
              step="0.01"
              value={price}
              onChange={(event) => setPrice(event.target.value)}
            />
          )}
        </Field>
        <Field label="Category">
          {(id) => (
            <select id={id} value={product.category} onChange={(event) => change({ category: event.target.value as Category })}>
              {CATEGORIES.map((category) => (
                <option key={category} value={category}>
                  {CATEGORY_NAMES[category]}
                </option>
              ))}
            </select>
          )}
        </Field>
        <Field label="Description">
          {(id) => (
            <textarea
              id={id}
              required
              rows={3}
              value={product.description}
              onChange={(event) => change({ description: event.target.value })}
            />
          )}
        </Field>
        <Field label="Details" hint="One per line.">
          {(id) => <textarea id={id} rows={4} value={details} onChange={(event) => setDetails(event.target.value)} />}
        </Field>
        <fieldset className="variants">
          <legend>Colours and stock</legend>
          {product.variants.map((variant, index) => (
            <div key={variant.id ?? `new-${index}`}>
              <input
                type="color"
                aria-label="Colour"
                value={variant.color}
                onChange={(event) => changeColour(index, { color: event.target.value })}
              />
              <input
                aria-label="Colour name"
                required
                value={variant.name}
                onChange={(event) => changeColour(index, { name: event.target.value })}
              />
              <input
                aria-label={`Stock of ${variant.name || 'this colour'}`}
                type="number"
                min="0"
                step="1"
                required
                value={variant.stock}
                onChange={(event) => changeColour(index, { stock: event.target.valueAsNumber || 0 })}
              />
              <button
                type="button"
                className="quiet"
                aria-label={`Remove ${variant.name || 'this colour'}`}
                disabled={product.variants.length === 1}
                onClick={() => change({ variants: product.variants.filter((_, n) => n !== index) })}
              >
                Remove
              </button>
              <div className="pictures">
                {variant.images.map((path) => (
                  <button
                    key={path}
                    type="button"
                    className="tile"
                    aria-label="Remove this picture"
                    title="Remove this picture"
                    onClick={() => changeColour(index, { images: variant.images.filter((image) => image !== path) })}
                  >
                    <Picture path={path} />
                  </button>
                ))}
                <label className="button quiet">
                  Add pictures
                  <input
                    type="file"
                    accept="image/jpeg,image/png,image/webp"
                    multiple
                    disabled={busy}
                    onChange={(event) => {
                      void addPictures(index, [...(event.target.files ?? [])]);
                      event.target.value = '';
                    }}
                  />
                </label>
              </div>
            </div>
          ))}
          <button type="button" className="quiet" onClick={() => change({ variants: [...product.variants, NEW_COLOUR] })}>
            Add a colour
          </button>
        </fieldset>
      </div>
      <aside>
        {first.images[0] && (
          <div className="tile">
            {product.model ? (
              <Model3D path={product.model} picture={first.images[0]} colour={first.name} name={product.name} />
            ) : (
              <Picture path={first.images[0]} alt="Main picture" />
            )}
          </div>
        )}
        <div className="pictures">
          <label className="button quiet">
            {product.model ? 'Replace 3D model' : 'Add a 3D model'}
            <input
              type="file"
              accept=".glb"
              disabled={busy}
              onChange={(event) => {
                void addModel(event.target.files?.[0]);
                event.target.value = '';
              }}
            />
          </label>
          {product.model && (
            <button type="button" className="quiet" onClick={() => change({ model: null })}>
              Remove 3D
            </button>
          )}
        </div>
        <label className="check">
          <input type="checkbox" checked={product.active} onChange={(event) => change({ active: event.target.checked })} />
          On sale
        </label>
        <label className="check">
          <input
            type="checkbox"
            checked={product.featured}
            onChange={(event) => change({ featured: event.target.checked })}
          />
          Show first in the shop
        </label>
        <Problem>{problem}</Problem>
        <div className="buttons">
          <button disabled={busy}>Save product</button>
          <Link className="button quiet" to="/admin/products">
            Discard
          </Link>
        </div>
      </aside>
    </form>
  );
}

/** The page for /admin/products/new and /admin/products/:id. */
export function EditProduct() {
  const { id = 'new' } = useParams();
  const adding = id === 'new';
  useTitle(adding ? 'Add a product' : 'Edit product');
  const { data: products, error } = useLoad(() => api.allProducts(), []);
  if (error) return <Problem>{error}</Problem>;
  if (!products) return <Loading />;
  const product = adding ? NEW_PRODUCT : products.find((one) => one.id === Number(id));
  if (!product)
    return (
      <EmptyPanel title="Product not found">
        <Link className="button" to="/admin/products">
          Back to products
        </Link>
      </EmptyPanel>
    );
  return (
    <>
      <h1>{adding ? 'Add a product' : product.name}</h1>
      <ProductEditor key={id} initial={product} />
    </>
  );
}
