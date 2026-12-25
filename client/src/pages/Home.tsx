import { useEffect } from 'react';
import { Link } from 'react-router';
import { CATEGORIES, type Category } from '../../../core/types';
import { api } from '../api';
import { Loading, Picture, Problem } from '../components/Pieces';
import { ProductCard } from '../components/ProductCard';
import { CATEGORY_NAMES } from '../names';
import { hideSplash } from '../splash';
import { switchLamp, useLamp } from '../state/lamp';
import { useLoad } from '../state/load';
import { useShop, useTitle } from '../state/shop';

// The landing page: five rooms in a row, the first a welcome and then one for each category, in the order of
// CATEGORIES. Each room has its words here and a picture.

const ROOM_WORDS: Record<Category, { title: string; text: string; picture: string }> = {
  furniture: {
    title: 'Sit somewhere good',
    text: 'A lounge chair low enough to sink into, and a silk pouf for your feet.',
    picture: '/products/lounge-chair-peacock-1.webp',
  },
  lighting: {
    title: 'Light it softly',
    text: 'Brushed copper on the wall, clear glass on the table.',
    picture: '/products/barn-light-copper-1.webp',
  },
  home: {
    title: 'Fill the shelves',
    text: 'Porcelain, plants and a speaker loud enough for the rooftop.',
    picture: '/products/garden-teacup-ivory-1.webp',
  },
  accessories: {
    title: 'Take some with you',
    text: 'A watch, runners and a bottle for the days you go out.',
    picture: '/products/summit-watch-gold-1.webp',
  },
};

function Rooms() {
  const lampOn = useLamp();
  const lamp = lampOn ? 'on' : 'off';
  useEffect(() => hideSplash(), []);

  return (
    <section className="rooms flat">
      <div className="rooms-view" aria-hidden="true">
        <picture>
          <source media="(max-width: 700px)" srcSet={api.fileUrl(`/products/hero-tall-${lamp}.webp`)} />
          <img src={api.fileUrl(`/products/hero-wide-${lamp}.webp`)} alt="" fetchPriority="high" />
        </picture>
      </div>
      <div className="room">
        <div className="bright">
          <h1>Settle in for the long evening</h1>
          <p>Sofas, lamps and small good things, delivered across Bangladesh.</p>
          <div className="buttons">
            <Link className="button" to="/shop">
              Shop everything
            </Link>
            <button type="button" className="quiet" onClick={switchLamp}>
              Turn the lamp {lampOn ? 'off' : 'on'}
            </button>
          </div>
        </div>
      </div>
      {CATEGORIES.map((category, index) => (
        <div className="room" key={category}>
          <div className={index % 2 ? 'bright' : 'deep'}>
            <h2>{ROOM_WORDS[category].title}</h2>
            <p>{ROOM_WORDS[category].text}</p>
            <Link className="button" to={`/shop?category=${category}`}>
              See {CATEGORY_NAMES[category].toLowerCase()}
            </Link>
          </div>
          <Picture path={ROOM_WORDS[category].picture} />
        </div>
      ))}
    </section>
  );
}

export function Home() {
  const { shop } = useShop();
  useTitle(shop.name);
  const { data: products, error } = useLoad(() => api.products(), []);
  return (
    <>
      <Rooms />
      <div className="title-row">
        <h2>Good places to start</h2>
        <Link to="/shop">See all</Link>
      </div>
      <Problem>{error}</Problem>
      {!products && !error && <Loading />}
      <div className="grid">
        {products?.slice(0, 8).map((product) => (
          <ProductCard key={product.id} product={product} />
        ))}
      </div>
    </>
  );
}
