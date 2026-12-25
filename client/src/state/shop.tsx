import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import { DEFAULT_SETTINGS, formatMoney } from '../../../core/config';
import type { ShopSettings } from '../../../core/types';
import { api } from '../api';

// The shop's settings, read once. Pages use useShop() and never keep a copy, so saving them changes every page.

interface ShopState {
  shop: ShopSettings;
  setShop: (shop: ShopSettings) => void;
}

const ShopContext = createContext<ShopState | null>(null);

export function ShopProvider({ children }: { children: ReactNode }) {
  const [shop, setShop] = useState<ShopSettings | null>(null);
  useEffect(() => {
    api.shop().then(setShop, () => setShop(DEFAULT_SETTINGS));
  }, []);
  return shop && <ShopContext value={{ shop, setShop }}>{children}</ShopContext>;
}

export function useShop() {
  const state = useContext(ShopContext);
  if (!state) throw new Error('useShop needs ShopProvider');
  return state;
}

/** The line at the very top of each page. */
export function noticeText(shop: ShopSettings) {
  if (!shop.open) return 'We are not taking new orders right now. Please come back later.';
  return shop.notice || `Delivery across Bangladesh, free from ${formatMoney(shop.freeFromCents)}`;
}

/** Names the browser tab after the page. */
export function useTitle(title: string) {
  const { name } = useShop().shop;
  useEffect(() => {
    document.title = title === name ? title : `${title} | ${name}`;
  }, [title, name]);
}
