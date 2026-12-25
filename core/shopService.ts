import { Config } from './config';
import { ShopError } from './errors';
import type { MemoryStore } from './memoryStore';
import { canMove, shopperCanCancel, staffMoves } from './orderStatus';
import type { PaymentContext, PaymentProvider, ReturnHint } from './payments';
import { priceCart } from './pricing';
import { toPublic } from './publicOrder';
import type { CatalogueQuery, OrderInput, OrderQuery } from './schemas';
import { TestProvider } from './testProvider';
import {
  ONLINE_METHODS,
  ORDER_STATUSES,
  PAYMENT_METHODS,
  type BestSeller,
  type CartItem,
  type Coupon,
  type CouponUse,
  type Customer,
  type Dashboard,
  type MethodOption,
  type OnlineMethod,
  type Order,
  type OrderPage,
  type OrderStatus,
  type PaymentAttempt,
  type PaymentMethod,
  type Product,
  type ProductInput,
  type PublicOrder,
  type Quote,
  type ShopSettings,
  type User,
} from './types';

// Every shop rule, again, for the demo, which has no server. server/Shop/ShopService.cs is the real shop:
// change it first, then this to match.

const PAGE_SIZE = Config.ordersPerPage;
const MINUTE = 60_000;
const DAY = 24 * 60 * MINUTE;
/** After a day, the shop stops asking a provider about a payment, and a person looks at it instead. */
const GIVE_UP_AFTER = DAY;
/** A payment the provider never answered the start of is given up after this. */
const START_TIMEOUT = 2 * MINUTE;

/** Days are days in Bangladesh (UTC+6, no summer time), whatever the clock of the computer says. */
const bangladeshDay = (ms: number) => new Date(ms + 6 * 60 * MINUTE).toISOString().slice(0, 10);
const inStock = (product: Product) => product.variants.some((v) => v.stock > 0);
const toSend = (order: Order) => order.status === 'placed' || order.status === 'packed';
const owesRefund = (order: Order) => order.payments.some((p) => p.status === 'refund_due');
/** Sales are orders that were not cancelled and are not waiting for payment. */
const isSale = (order: Order) => order.status !== 'cancelled' && order.status !== 'awaiting_payment';
const sum = <T>(list: T[], of: (item: T) => number) => list.reduce((total, item) => total + of(item), 0);
const age = (iso: string) => Date.now() - Date.parse(iso);

const SORTS: Record<CatalogueQuery['sort'], (a: Product, b: Product) => number> = {
  featured: (a, b) => Number(b.featured) - Number(a.featured) || a.id - b.id,
  'price-asc': (a, b) => a.priceCents - b.priceCents,
  'price-desc': (a, b) => b.priceCents - a.priceCents,
  name: (a, b) => a.name.localeCompare(b.name),
};

export type Providers = Partial<Record<OnlineMethod, PaymentProvider>>;

export class ShopService {
  private store: MemoryStore;
  private providers: Providers;

  constructor(store: MemoryStore, providers: Providers) {
    this.store = store;
    this.providers = providers;
  }

  catalogue(query: CatalogueQuery): Product[] {
    const words = query.search?.toLowerCase().split(/\s+/).filter(Boolean) ?? [];
    return this.store
      .products()
      .filter((product) => {
        const text = [product.name, product.category, product.description, ...product.variants.map((v) => v.name)]
          .join(' ')
          .toLowerCase();
        return (
          product.active &&
          (!query.category || product.category === query.category) &&
          (!query.inStock || inStock(product)) &&
          words.every((word) => text.includes(word))
        );
      })
      .sort(SORTS[query.sort]);
  }

  product(slug: string): Product {
    const product = this.store.products().find((p) => p.active && p.slug === slug);
    if (!product) throw new ShopError(404, 'We could not find that product.');
    return product;
  }

  quote(items: CartItem[], coupon: string | null, district: string | null): Quote {
    const found = coupon ? this.store.coupon(coupon) : undefined;
    return priceCart(items, this.store.products(), coupon, found, district, this.store.settings());
  }

  settings(): ShopSettings {
    return this.store.settings();
  }

  /** The ways to pay that are both connected and switched on in the settings. */
  paymentMethods(): MethodOption[] {
    const switchedOn = this.store.settings().paymentMethods;
    return this.connected().filter((option) => switchedOn.includes(option.method));
  }

  private connected(): MethodOption[] {
    return [
      ...ONLINE_METHODS.flatMap((method) => {
        const provider = this.providers[method];
        return provider ? [{ method, test: provider.test }] : [];
      }),
      { method: 'cash_on_delivery', test: false },
    ];
  }

  /** The order an earlier request with this key placed, if there was one. */
  repeated(requestKey: string): PublicOrder | null {
    const order = this.store.orderByRequestKey(requestKey);
    return order ? toPublic(order) : null;
  }

  /** Holds the stock first. Cash orders are placed at once; online orders wait for their payment. */
  placeOrder(input: OrderInput, user: User | null): PublicOrder {
    const earlier = this.repeated(input.requestKey);
    if (earlier) return earlier;
    this.requireMethod(input.paymentMethod);
    return toPublic(
      this.store.transaction(() => {
        const quote = this.quote(input.items, input.coupon, input.address.district);
        if (quote.problems.length) throw new ShopError(409, quote.problems.join(' '));
        for (const line of quote.lines)
          if (!this.store.takeStock(line.variantId, line.qty))
            throw new ShopError(409, `${line.name} in ${line.variantName} just sold out.`);
        const now = new Date().toISOString();
        const status: OrderStatus = input.paymentMethod === 'cash_on_delivery' ? 'placed' : 'awaiting_payment';
        return this.store.createOrder({
          token: crypto.randomUUID(),
          requestKey: input.requestKey,
          userId: user?.id ?? null,
          email: input.email,
          address: input.address,
          lines: quote.lines.map(({ variantId, productSlug, name, variantName, unitCents, qty }) => ({
            variantId,
            productSlug,
            name,
            variantName,
            unitCents,
            qty,
          })),
          events: [{ status, at: now }],
          subtotalCents: quote.subtotalCents,
          discountCents: quote.discountCents,
          shippingCents: quote.shippingCents,
          totalCents: quote.totalCents,
          couponCode: quote.couponCode,
          paymentMethod: input.paymentMethod,
          paymentStatus: 'unpaid',
          payments: [],
          status,
          createdAt: now,
        });
      }),
    );
  }

  /** Opens a payment attempt and returns the provider's page. Choosing cash places the order instead. */
  async startPayment(token: string, method: PaymentMethod, context: PaymentContext): Promise<{ redirectUrl: string }> {
    this.requireMethod(method);
    const backToOrder = { redirectUrl: `/order/${token}` };
    const { order, unreachable } = await this.settle(this.findByToken(token).id);
    if (order.status !== 'awaiting_payment') return backToOrder;
    if (unreachable) throw new ShopError(503, 'We are still checking your last payment. Please try again in a minute.');
    order.paymentMethod = method;
    if (method === 'cash_on_delivery') {
      this.applyStatus(order, 'placed');
      return backToOrder;
    }
    const attempt: PaymentAttempt = {
      id: `${order.number.replace(/\W/g, '')}N${order.payments.length + 1}`,
      method,
      reference: null,
      transactionId: null,
      amountCents: order.totalCents,
      status: 'open',
      createdAt: new Date().toISOString(),
    };
    order.payments.push(attempt);
    this.store.updateOrder(order);
    // The provider is asked outside any transaction, and the order is read again afterwards.
    try {
      const { reference, redirectUrl } = await this.providers[method]!.start({
        id: attempt.id,
        orderToken: token,
        cents: attempt.amountCents,
        customer: { ...order.address, email: order.email, ip: context.ip },
        ...context.urls(token),
      });
      this.changeAttempt(order.id, attempt.id, (a) => {
        a.reference = reference;
      });
      return { redirectUrl };
    } catch (error) {
      console.error('Could not start payment', attempt.id, error);
      this.changeAttempt(order.id, attempt.id, (a) => {
        a.status = 'failed';
      });
      throw new ShopError(502, 'That payment service is not answering. Try again, or choose another way to pay.');
    }
  }

  /**
   * The shopper came back from the provider. That address can be forged, so what it says is only a hint,
   * used only for the attempt it names, and only while the order still waits. The provider decides.
   */
  async paymentReturned(token: string, query: Record<string, string>, cancelled = false): Promise<PublicOrder> {
    const order = this.findByToken(token);
    const named = Object.values(query);
    const said = cancelled ? 'cancel' : String(query.status ?? '');
    const hint: ReturnHint = /success/i.test(said) ? 'success' : /cancel|fail|abort|declin/i.test(said) ? 'failed' : null;
    const usable = order.status === 'awaiting_payment' ? hint : null;
    const { order: settled } = await this.settle(order.id, (attempt) =>
      attempt.reference !== null && named.includes(attempt.reference) ? usable : null,
    );
    return toPublic(settled);
  }

  async checkPayment(token: string): Promise<PublicOrder> {
    return toPublic((await this.settle(this.findByToken(token).id)).order);
  }

  /** The pretend payment page's answer. Only there when the pretend provider is. */
  async finishTestPayment(token: string, approve: boolean): Promise<PublicOrder> {
    const attempt = this.findByToken(token).payments.findLast((a) => a.status === 'open');
    const provider = attempt && this.providers[attempt.method];
    if (!attempt || !(provider instanceof TestProvider)) throw new ShopError(404, 'There is no test payment to finish.');
    provider.finish(attempt.reference ?? attempt.id, approve);
    return this.checkPayment(token);
  }

  /**
   * Runs each minute. Asks about payments whose shopper never came back, and cancels orders still unpaid
   * a payment window after their last try, which returns their stock.
   */
  async settleUnpaid(): Promise<void> {
    for (const { id } of this.store.unsettledOrders()) {
      const { order, unreachable } = await this.settle(id);
      const tooOld = age(order.createdAt) > GIVE_UP_AFTER;
      const windowOver = age(order.payments.at(-1)?.createdAt ?? order.createdAt) > Config.paymentWindowMinutes * MINUTE;
      if (order.status === 'awaiting_payment' && windowOver && (!unreachable || tooOld)) this.applyStatus(order, 'cancelled');
      if (tooOld) {
        for (const attempt of order.payments) if (attempt.status === 'open') attempt.status = 'failed';
        this.store.updateOrder(order);
      }
    }
  }

  orderByToken(token: string): PublicOrder {
    return toPublic(this.findByToken(token));
  }

  myOrders(user: User | null): PublicOrder[] {
    if (!user) throw new ShopError(401, 'Sign in to see your orders.');
    return this.store.orders({ userId: user.id }).map(toPublic);
  }

  async cancelByCustomer(token: string): Promise<PublicOrder> {
    const order = this.findByToken(token);
    if (!shopperCanCancel(order.status))
      throw new ShopError(409, `This order is already ${order.status}, so it can no longer be cancelled here.`);
    return this.cancel(order);
  }

  allProducts(user: User | null): Product[] {
    this.requireAdmin(user);
    return this.store.products();
  }

  saveProduct(user: User | null, input: ProductInput): Product {
    this.requireAdmin(user);
    const products = this.store.products();
    const existing = products.find((p) => p.id === input.id);
    if (input.id && !existing) throw new ShopError(404, 'That product no longer exists.');
    if (products.some((p) => p.slug === input.slug && p.id !== input.id))
      throw new ShopError(409, 'Another product already uses that web address.');
    const colours = new Set(existing?.variants.map((v) => v.id));
    if (input.variants.some((v) => v.id && !colours.has(v.id)))
      throw new ShopError(409, 'A colour on this product changed. Reload and try again.');
    return this.store.transaction(() => this.store.saveProduct(input));
  }

  allOrders(user: User | null, { search, show, page }: OrderQuery): OrderPage {
    this.requireAdmin(user);
    const words = search.toLowerCase().split(/\s+/).filter(Boolean);
    const found = this.store.orders().filter((order) => {
      if (show === 'to_send' ? !toSend(order) : show === 'refunds' ? !owesRefund(order) : show !== 'all' && order.status !== show)
        return false;
      const { name, phone, line1, area, district } = order.address;
      const text = [
        order.number,
        order.email,
        name,
        phone,
        line1,
        area,
        district,
        ...order.lines.map((line) => `${line.name} ${line.variantName}`),
        ...order.payments.map((p) => p.transactionId),
      ]
        .join(' ')
        .toLowerCase();
      return words.every((word) => text.includes(word));
    });
    return { orders: found.slice((page - 1) * PAGE_SIZE, page * PAGE_SIZE).map(toPublic), total: found.length };
  }

  async moveOrder(user: User | null, id: number, status: OrderStatus): Promise<PublicOrder> {
    this.requireAdmin(user);
    const order = this.findById(id);
    if (!staffMoves(order.status).includes(status))
      throw new ShopError(409, `An order that is ${order.status.replace('_', ' ')} cannot become ${status}.`);
    if (status === 'cancelled') return this.cancel(order);
    if (status === 'delivered' && order.paymentMethod === 'cash_on_delivery') order.paymentStatus = 'paid';
    this.applyStatus(order, status);
    return toPublic(order);
  }

  /** Staff sent the money back themselves, as for Nagad, which has no refund call here. */
  markRefunded(user: User | null, id: number): PublicOrder {
    this.requireAdmin(user);
    const order = this.findById(id);
    for (const attempt of order.payments) if (attempt.status === 'refund_due') this.setRefunded(order, attempt);
    this.store.updateOrder(order);
    return toPublic(order);
  }

  dashboard(user: User | null, days: number): Dashboard {
    this.requireAdmin(user);
    const dates = Array.from({ length: days }, (_, i) => bangladeshDay(Date.now() - (days - 1 - i) * DAY));
    const beforeStart = bangladeshDay(Date.now() - (2 * days - 1) * DAY);
    const orders = this.store.orders();
    const dayOf = (order: Order) => bangladeshDay(Date.parse(order.createdAt));
    const recent = orders.filter((o) => dayOf(o) >= dates[0]);
    const sales = recent.filter(isSale);
    const salesBefore = orders.filter((o) => isSale(o) && dayOf(o) >= beforeStart && dayOf(o) < dates[0]);
    const totals = (list: Order[]) => ({ orders: list.length, salesCents: sum(list, (o) => o.totalCents) });
    const sellers = new Map<string, BestSeller>();
    for (const line of sales.flatMap((o) => o.lines)) {
      const seller = sellers.get(line.productSlug) ?? { slug: line.productSlug, name: line.name, qty: 0, salesCents: 0 };
      seller.qty += line.qty;
      seller.salesCents += line.qty * line.unitCents;
      sellers.set(line.productSlug, seller);
    }
    const { lowStockFrom } = this.store.settings();
    return {
      ...totals(sales),
      before: totals(salesBefore),
      days: dates.map((date) => ({ date, ...totals(sales.filter((o) => dayOf(o) === date)) })),
      statuses: ORDER_STATUSES.map((status) => ({ status, orders: recent.filter((o) => o.status === status).length })),
      methods: PAYMENT_METHODS.map((method) => ({ method, ...totals(sales.filter((o) => o.paymentMethod === method)) })),
      bestSellers: [...sellers.values()].sort((a, b) => b.qty - a.qty || b.salesCents - a.salesCents).slice(0, 5),
      toSend: orders.filter(toSend).length,
      refundsDue: orders.filter(owesRefund).length,
      lowStock: this.store
        .products()
        .filter((p) => p.active)
        .flatMap((p) => p.variants.map((v) => ({ productId: p.id, product: p.name, variant: v.name, stock: v.stock })))
        .filter((row) => row.stock <= lowStockFrom)
        .sort((a, b) => a.stock - b.stock),
      latest: recent.slice(0, 5).map(toPublic),
    };
  }

  saveSettings(user: User | null, settings: ShopSettings): ShopSettings {
    this.requireAdmin(user);
    if (!this.connected().some((option) => settings.paymentMethods.includes(option.method)))
      throw new ShopError(400, 'Keep at least one way to pay that is connected.');
    this.store.saveSettings(settings);
    return settings;
  }

  coupons(user: User | null): CouponUse[] {
    this.requireAdmin(user);
    const counted = this.store.orders().filter((o) => o.status !== 'cancelled');
    return this.store.coupons().map((c) => ({ ...c, orders: counted.filter((o) => o.couponCode === c.code).length }));
  }

  saveCoupon(user: User | null, coupon: Coupon) {
    this.requireAdmin(user);
    this.store.saveCoupon(coupon);
  }

  deleteCoupon(user: User | null, code: string) {
    this.requireAdmin(user);
    if (!this.store.deleteCoupon(code)) throw new ShopError(404, 'That code no longer exists.');
  }

  /** Everyone who has an account or has ordered, newest order first. Guests are known by their email. */
  customers(user: User | null, accounts: User[]): Customer[] {
    this.requireAdmin(user);
    const ordersOf = new Map<string, Order[]>(accounts.map((account) => [account.email, []]));
    for (const order of this.store.orders()) {
      const email = accounts.find((a) => a.id === order.userId)?.email ?? order.email;
      ordersOf.set(email, [...(ordersOf.get(email) ?? []), order]);
    }
    return [...ordersOf]
      .map(([email, orders]) => {
        const account = accounts.find((a) => a.email === email);
        const sales = orders.filter(isSale);
        return {
          email,
          name: account?.name ?? orders[0].address.name,
          phone: orders[0]?.address.phone ?? null,
          hasAccount: account !== undefined,
          orders: sales.length,
          spentCents: sum(sales, (o) => o.totalCents),
          lastOrderAt: orders[0]?.createdAt ?? null,
        };
      })
      .sort((a, b) => (b.lastOrderAt ?? '').localeCompare(a.lastOrderAt ?? '') || a.email.localeCompare(b.email));
  }

  /**
   * Asks the providers about an order's open payments. `unreachable` says a provider could not be asked,
   * so nobody should give up on the money yet.
   */
  private async settle(orderId: number, hint: (attempt: PaymentAttempt) => ReturnHint = () => null) {
    let unreachable = false;
    for (const attempt of this.findById(orderId).payments) {
      if (attempt.status !== 'open') continue;
      if (!attempt.reference) {
        if (age(attempt.createdAt) > START_TIMEOUT)
          this.changeAttempt(orderId, attempt.id, (a) => {
            a.status = 'failed';
          });
        continue;
      }
      try {
        const provider = this.providers[attempt.method];
        if (!provider) throw new Error(`${attempt.method} is no longer connected`);
        const result = await provider.confirm(attempt.reference, hint(attempt));
        if (result.status === 'failed')
          this.changeAttempt(orderId, attempt.id, (a) => {
            a.status = 'failed';
          });
        if (result.status === 'paid') {
          if (result.cents !== attempt.amountCents)
            throw new Error(`Amount differs: expected ${attempt.amountCents}, provider says ${result.cents}`);
          await this.recordPaid(orderId, attempt.id, result.transactionId);
        }
      } catch (error) {
        unreachable = true;
        console.error('Could not confirm payment', attempt.id, error);
      }
    }
    return { order: this.findById(orderId), unreachable };
  }

  /** Only a paid answer with the exact amount places the order. Money that comes twice, or after a cancel, goes back. */
  private async recordPaid(orderId: number, attemptId: string, transactionId: string) {
    const order = this.findById(orderId);
    const attempt = order.payments.find((a) => a.id === attemptId)!;
    if (attempt.status !== 'open') return;
    attempt.status = 'paid';
    attempt.transactionId = transactionId;
    if (order.status === 'cancelled' || order.paymentStatus === 'paid') {
      attempt.status = 'refund_due';
      this.store.updateOrder(order);
      await this.refund(orderId);
      return;
    }
    order.paymentStatus = 'paid';
    order.paymentMethod = attempt.method;
    if (order.status === 'awaiting_payment') this.applyStatus(order, 'placed');
    else this.store.updateOrder(order);
  }

  private changeAttempt(orderId: number, attemptId: string, change: (attempt: PaymentAttempt) => void) {
    const order = this.findById(orderId);
    const attempt = order.payments.find((a) => a.id === attemptId)!;
    if (attempt.status !== 'open') return;
    change(attempt);
    this.store.updateOrder(order);
  }

  private async cancel(order: Order): Promise<PublicOrder> {
    for (const attempt of order.payments) if (attempt.status === 'paid') attempt.status = 'refund_due';
    const refund = order.payments.some((a) => a.status === 'refund_due');
    this.applyStatus(order, 'cancelled');
    if (refund) await this.refund(order.id);
    return toPublic(this.findById(order.id));
  }

  /** Sends back what is due. What a provider cannot send back stays "refund due" for staff. */
  private async refund(orderId: number) {
    for (const attempt of this.findById(orderId).payments) {
      if (attempt.status !== 'refund_due') continue;
      try {
        const outcome = await this.providers[attempt.method]?.refund({
          reference: attempt.reference,
          transactionId: attempt.transactionId,
          cents: attempt.amountCents,
        });
        if (outcome !== 'done') continue;
        const order = this.findById(orderId);
        this.setRefunded(order, order.payments.find((a) => a.id === attempt.id)!);
        this.store.updateOrder(order);
      } catch (error) {
        console.error('Refund needs a person', attempt.id, error);
      }
    }
  }

  private setRefunded(order: Order, attempt: PaymentAttempt) {
    attempt.status = 'refunded';
    if (order.status === 'cancelled') order.paymentStatus = 'refunded';
  }

  /** The only way an order's state changes. Records the event, and returns the stock on cancel. */
  private applyStatus(order: Order, status: OrderStatus) {
    if (!canMove(order.status, status)) throw new Error(`${order.number} cannot go from ${order.status} to ${status}`);
    this.store.transaction(() => {
      order.status = status;
      order.events.push({ status, at: new Date().toISOString() });
      this.store.updateOrder(order);
      if (status === 'cancelled') for (const line of order.lines) this.store.returnStock(line.variantId, line.qty);
    });
  }

  private findById(id: number): Order {
    const order = this.store.orderById(id);
    if (!order) throw new ShopError(404, 'We could not find that order.');
    return order;
  }

  private findByToken(token: string): Order {
    const order = this.store.orderByToken(token);
    if (!order) throw new ShopError(404, 'We could not find that order.');
    return order;
  }

  private requireMethod(method: PaymentMethod) {
    if (!this.paymentMethods().some((option) => option.method === method))
      throw new ShopError(400, 'That way to pay is not available. Choose another.');
  }

  private requireAdmin(user: User | null) {
    if (!user) throw new ShopError(401, 'Sign in first.');
    if (user.role !== 'admin') throw new ShopError(403, 'Only shop staff can do that.');
  }
}
