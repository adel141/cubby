import { DEFAULT_SETTINGS } from './config';
import type { Coupon, NewOrder, Order, Product, ProductInput, ShopSettings, Variant } from './types';

/**
 * The demo's Store, kept in memory: the same methods as server/Data/Store.cs over SQLite.
 * Everything handed out is a copy, so a page cannot change the shop by changing what it was given.
 */
export class MemoryStore {
  private state = {
    products: [] as Product[],
    coupons: [] as Coupon[],
    settings: DEFAULT_SETTINGS,
    orders: [] as Order[],
    nextId: 1,
  };

  constructor(products: ProductInput[] = [], coupons: Coupon[] = []) {
    this.state.coupons = [...coupons];
    for (const product of products) this.saveProduct(product);
  }

  products(): Product[] {
    return structuredClone(this.state.products);
  }

  saveProduct(input: ProductInput): Product {
    const product: Product = {
      ...structuredClone(input),
      id: input.id ?? this.state.nextId++,
      variants: input.variants.map((variant) => ({ ...variant, id: variant.id ?? this.state.nextId++ })),
    };
    const at = this.state.products.findIndex((p) => p.id === product.id);
    if (at === -1) this.state.products.push(product);
    else this.state.products[at] = product;
    return structuredClone(product);
  }

  private variant(id: number): Variant | undefined {
    return this.state.products.flatMap((p) => p.variants).find((v) => v.id === id);
  }

  /** Checks and subtracts in one step: false when there is not enough. */
  takeStock(variantId: number, qty: number): boolean {
    const variant = this.variant(variantId);
    if (!variant || variant.stock < qty) return false;
    variant.stock -= qty;
    return true;
  }

  returnStock(variantId: number, qty: number) {
    const variant = this.variant(variantId);
    if (variant) variant.stock += qty;
  }

  coupon(code: string): Coupon | undefined {
    return this.state.coupons.find((c) => c.code === code);
  }

  coupons(): Coupon[] {
    return structuredClone(this.state.coupons).sort((a, b) => a.code.localeCompare(b.code));
  }

  saveCoupon(coupon: Coupon) {
    this.deleteCoupon(coupon.code);
    this.state.coupons.push(coupon);
  }

  deleteCoupon(code: string): boolean {
    const kept = this.state.coupons.filter((c) => c.code !== code);
    const deleted = kept.length < this.state.coupons.length;
    this.state.coupons = kept;
    return deleted;
  }

  settings(): ShopSettings {
    return structuredClone(this.state.settings);
  }

  saveSettings(settings: ShopSettings) {
    this.state.settings = structuredClone(settings);
  }

  createOrder(input: NewOrder): Order {
    const id = this.state.orders.length + 1;
    const order: Order = { ...structuredClone(input), id, number: `CB-${1000 + id}` };
    this.state.orders.push(order);
    return structuredClone(order);
  }

  updateOrder(order: Order) {
    const at = this.state.orders.findIndex((o) => o.id === order.id);
    this.state.orders[at] = structuredClone(order);
  }

  /** Newest first. */
  orders({ userId }: { userId?: number } = {}): Order[] {
    const found = this.state.orders.filter((o) => userId === undefined || o.userId === userId);
    return structuredClone(found).reverse();
  }

  /** Orders still waiting for money, or with a payment the provider has not answered about. */
  unsettledOrders(): Order[] {
    return this.orders().filter((o) => o.status === 'awaiting_payment' || o.payments.some((p) => p.status === 'open'));
  }

  private findOrder(match: (order: Order) => boolean): Order | undefined {
    const order = this.state.orders.find(match);
    return order && structuredClone(order);
  }

  orderById(id: number) {
    return this.findOrder((o) => o.id === id);
  }

  orderByToken(token: string) {
    return this.findOrder((o) => o.token === token);
  }

  orderByRequestKey(requestKey: string) {
    return this.findOrder((o) => o.requestKey === requestKey);
  }

  /** All or nothing: when the work throws, everything it changed is put back. */
  transaction<T>(work: () => T): T {
    const before = structuredClone(this.state);
    try {
      return work();
    } catch (error) {
      this.state = before;
      throw error;
    }
  }
}
