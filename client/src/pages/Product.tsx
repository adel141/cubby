import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { formatMoney } from '../../../core/config';
import type { Product as ProductData, ShopSettings } from '../../../core/types';
import { api } from '../api';
import { Model3D } from '../components/Model3D';
import { methodList } from '../components/Payment';
import { EmptyPanel, Loading, Picture, Stepper } from '../components/Pieces';
import { ProductCard } from '../components/ProductCard';
import { CATEGORY_NAMES } from '../names';
import { useCart } from '../state/cart';
import { useLoad } from '../state/load';
import { useShop, useTitle } from '../state/shop';

const deliveryLine = (shop: ShopSettings) =>
  `Delivery is ${formatMoney(shop.insideDhakaCents)} in Dhaka and ${formatMoney(shop.outsideDhakaCents)} elsewhere, free from ${formatMoney(shop.freeFromCents)}.`;

const stockLine = (stock: number) => (stock === 0 ? 'Sold out in this colour' : stock <= 5 ? `Only ${stock} left` : 'In stock');

/** The model and pictures of the chosen colour, and the box to buy it from. */
function Buy({ product }: { product: ProductData }) {
  const cart = useCart();
  const { shop } = useShop();
  const { data: methods } = useLoad(() => api.paymentMethods(), []);
  const [variant, setVariant] = useState(product.variants.find((each) => each.stock > 0) ?? product.variants[0]);
  // The model shows first when there is one. If it cannot be shown, the pictures take over.
  const [model, setModel] = useState(product.model);
  const [picture, setPicture] = useState(model ? -1 : 0);
  const inModel = picture === -1;
  const [qty, setQty] = useState(1);
  const [added, setAdded] = useState(false);
  const inCart = cart.items.find((item) => item.variantId === variant.id)?.qty ?? 0;
  const room = Math.min(variant.stock, shop.maxQtyPerLine) - inCart;

  return (
    <div className="product-page">
      <div className="gallery">
        <div className="tile">
          {model && inModel ? (
            <Model3D
              path={model}
              picture={variant.images[0]}
              colour={variant.name}
              name={product.name}
              onFail={() => {
                setModel(null);
                setPicture(0);
              }}
            />
          ) : (
            <Picture path={variant.images[picture] ?? variant.images[0]} alt={`${product.name} in ${variant.name}`} />
          )}
        </div>
        {(model || variant.images.length > 1) && (
          <div className="views" role="group" aria-label="Views">
            {model && (
              <button type="button" className="view-3d" aria-pressed={inModel} onClick={() => setPicture(-1)}>
                3D
              </button>
            )}
            {variant.images.map((path, index) => (
              <button
                key={path}
                type="button"
                className="tile"
                aria-label={`Picture ${index + 1}`}
                aria-pressed={!inModel && picture === index}
                onClick={() => setPicture(index)}
              >
                <Picture path={path} />
              </button>
            ))}
          </div>
        )}
      </div>
      <div className="buy deep">
        <Link to={`/shop?category=${product.category}`}>{CATEGORY_NAMES[product.category]}</Link>
        <h1>{product.name}</h1>
        <p className="money">{formatMoney(product.priceCents)}</p>
        <p>{product.description}</p>
        <fieldset className="swatches">
          <legend>Colour: {variant.name}</legend>
          {product.variants.map((each) => (
            <label key={each.id} title={each.name}>
              <input
                type="radio"
                name="colour"
                checked={each.id === variant.id}
                aria-label={each.name}
                onChange={() => {
                  setVariant(each);
                  setQty(1);
                  if (!inModel) setPicture(0);
                  setAdded(false);
                }}
              />
              <span style={{ background: each.color }} className={each.stock ? '' : 'out'} />
            </label>
          ))}
        </fieldset>
        <p className="stock">{stockLine(variant.stock)}</p>
        <div className="buy-row">
          <Stepper qty={qty} max={Math.max(1, room)} onChange={setQty} label={product.name} />
          <button
            type="button"
            disabled={room < 1}
            onClick={() => {
              cart.add(variant.id, qty);
              setQty(1);
              setAdded(true);
            }}
          >
            {variant.stock === 0 ? 'Sold out' : room < 1 ? 'All of these are in your cart' : 'Add to cart'}
          </button>
        </div>
        <p role="status" className="added">
          {added && (
            <>
              Added to your cart. <Link to="/cart">View cart</Link>
            </>
          )}
        </p>
        <ul className="facts">
          {product.details.map((detail) => (
            <li key={detail}>{detail}</li>
          ))}
        </ul>
        <p className="assurance">
          {deliveryLine(shop)} {methods && methods.length > 0 && <>Pay with {methodList(methods)}.</>}
        </p>
      </div>
    </div>
  );
}

export function Product() {
  const { slug = '' } = useParams();
  const { data, error } = useLoad(async () => {
    const [product, all] = await Promise.all([api.product(slug), api.products()]);
    const others = all.filter((each) => each.id !== product.id);
    const related = [
      ...others.filter((each) => each.category === product.category),
      ...others.filter((each) => each.category !== product.category),
    ].slice(0, 4);
    return { product, related };
  }, [slug]);
  useTitle(data?.product.name ?? 'Product');

  if (error)
    return (
      <EmptyPanel title="Product not available">
        <p>{error}</p>
        <Link className="button" to="/shop">
          Back to the shop
        </Link>
      </EmptyPanel>
    );
  if (!data) return <Loading />;
  return (
    <>
      <Buy key={data.product.id} product={data.product} />
      <h2>You might also like</h2>
      <div className="grid">
        {data.related.map((product) => (
          <ProductCard key={product.id} product={product} />
        ))}
      </div>
    </>
  );
}
