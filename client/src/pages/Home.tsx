import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { formatMoney } from '../../../core/config';
import { CATEGORIES, type Category, type Product } from '../../../core/types';
import { api } from '../api';
import { Loading, Picture, Problem } from '../components/Pieces';
import { ProductCard } from '../components/ProductCard';
import { CATEGORY_NAMES } from '../names';
import { hideSplash, showProgress } from '../splash';
import { switchLamp, useLamp } from '../state/lamp';
import { useLoad } from '../state/load';
import { useShop, useTitle } from '../state/shop';
import type { Landing } from '../three/landing';

// The landing page: five rooms in a row, the first a welcome and then one for each category, in the order of
// CATEGORIES. The words are here; what stands in each room is in ROOMS in three/landing.ts, in the same order.
// The camera walks along the rooms as the page scrolls. Until the first room is ready, and for good when there is
// no WebGL, a capture of it shows instead, and each category room gets a picture.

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

function Rooms({ products }: { products?: Product[] }) {
  const section = useRef<HTMLElement>(null);
  const canvas = useRef<HTMLCanvasElement>(null);
  const label = useRef<HTMLParagraphElement>(null);
  const navigate = useNavigate();
  const [state, setState] = useState<'loading' | 'ready' | 'flat'>('loading');
  const [hover, setHover] = useState<{ slug: string; isLamp: boolean } | null>(null);
  const lampOn = useLamp();
  const lamp = lampOn ? 'on' : 'off';
  const hovered = products?.find((product) => product.slug === hover?.slug);

  useEffect(() => {
    let cancelled = false;
    let landing: Landing | undefined;
    // The view stays on screen while the rooms' words scroll past it; each screen of scrolling is one room. The
    // walk eases in and out, and pauses at each room.
    const walk = () => {
      const view = canvas.current!.getBoundingClientRect();
      const along = (view.top - section.current!.getBoundingClientRect().top) / view.height;
      const room = Math.floor(Math.max(0, along));
      const part = Math.min(1, Math.max(0, (along - room - 0.2) / 0.6));
      landing?.walkTo(room + part * part * (3 - 2 * part));
    };
    const flat = () => {
      setState('flat');
      hideSplash();
    };
    import('../three/landing')
      .then(({ createLanding }) => {
        if (cancelled) return;
        landing = createLanding(canvas.current!, {
          modelUrl: (slug) => api.fileUrl(`/models/${slug}.glb`),
          onProgress: showProgress,
          onReady: () => {
            setState('ready');
            hideSplash();
          },
          onFail: flat,
          onHover: (slug, isLamp, x, y) => {
            setHover((now) => (now?.slug === slug ? now : slug ? { slug, isLamp } : null));
            if (label.current) label.current.style.translate = `${x + 16}px ${y + 16}px`;
          },
          onPick: (slug, isLamp) => (isLamp ? switchLamp() : navigate(`/product/${slug}`)),
        });
        addEventListener('scroll', walk, { passive: true });
        walk();
      })
      .catch(() => cancelled || flat());
    return () => {
      cancelled = true;
      removeEventListener('scroll', walk);
      landing?.dispose();
    };
  }, [navigate]);

  return (
    <section className={`rooms ${state}`} ref={section}>
      <div className="rooms-view" aria-hidden="true">
        <picture>
          <source media="(max-width: 700px)" srcSet={api.fileUrl(`/products/hero-tall-${lamp}.webp`)} />
          <img src={api.fileUrl(`/products/hero-wide-${lamp}.webp`)} alt="" fetchPriority="high" />
        </picture>
        <canvas ref={canvas} />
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
          {state === 'flat' && <Picture path={ROOM_WORDS[category].picture} />}
        </div>
      ))}
      <p className="room-label" ref={label} hidden={!hovered}>
        {hovered &&
          (hover?.isLamp ? (
            <>
              Turn the lamp <b>{lampOn ? 'off' : 'on'}</b>
            </>
          ) : (
            <>
              {hovered.name} <b>{formatMoney(hovered.priceCents)}</b>
            </>
          ))}
      </p>
    </section>
  );
}

export function Home() {
  const { shop } = useShop();
  useTitle(shop.name);
  const { data: products, error } = useLoad(() => api.products(), []);
  return (
    <>
      <Rooms products={products} />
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
