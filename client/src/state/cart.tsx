import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import { cartItems } from '../../../core/schemas';
import type { CartItem } from '../../../core/types';
import { api } from '../api';
import { useLoad } from './load';
import { useShop } from './shop';

// The cart is kept in this browser only: colours and quantities, never prices. The server prices it each time.

const KEY = 'cubby-cart';

interface CartState {
  items: CartItem[];
  coupon: string | null;
  setCoupon: (code: string | null) => void;
  count: number;
  add: (variantId: number, qty: number) => void;
  setQty: (variantId: number, qty: number) => void;
  clear: () => void;
}

const CartContext = createContext<CartState | null>(null);

function saved(): CartItem[] {
  try {
    return cartItems.parse(JSON.parse(localStorage.getItem(KEY) ?? '[]'));
  } catch {
    return [];
  }
}

export function CartProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState(saved);
  const [coupon, setCoupon] = useState<string | null>(null);
  const { maxQtyPerLine } = useShop().shop;
  const most = (qty: number) => Math.min(maxQtyPerLine, qty);

  useEffect(() => {
    try {
      localStorage.setItem(KEY, JSON.stringify(items));
    } catch {
      // Storage can be refused. The cart then lasts until the page closes.
    }
  }, [items]);

  const state: CartState = {
    items,
    coupon,
    setCoupon,
    count: items.reduce((sum, item) => sum + item.qty, 0),
    add: (variantId, qty) =>
      setItems((now) =>
        now.some((item) => item.variantId === variantId)
          ? now.map((item) => (item.variantId === variantId ? { ...item, qty: most(item.qty + qty) } : item))
          : [...now, { variantId, qty: most(qty) }],
      ),
    setQty: (variantId, qty) =>
      setItems((now) =>
        qty < 1
          ? now.filter((item) => item.variantId !== variantId)
          : now.map((item) => (item.variantId === variantId ? { ...item, qty: most(qty) } : item)),
      ),
    clear: () => {
      setItems([]);
      setCoupon(null);
    },
  };
  return <CartContext value={state}>{children}</CartContext>;
}

export function useCart() {
  const state = useContext(CartContext);
  if (!state) throw new Error('useCart needs CartProvider');
  return state;
}

/** The cart priced by the shop, again whenever it changes. Without a district, delivery is priced for Dhaka. */
export function useQuote(district: string | null = null) {
  const { items, coupon } = useCart();
  return useLoad(() => api.quote(items, coupon, district), [items, coupon, district]);
}
