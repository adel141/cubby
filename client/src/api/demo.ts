import { z } from 'zod';
import { ShopError } from '../../../core/errors';
import { MemoryStore } from '../../../core/memoryStore';
import type { PaymentContext } from '../../../core/payments';
import {
  catalogueInput,
  couponInput,
  orderInput,
  orderQueryInput,
  productInput,
  quoteInput,
  settingsInput,
} from '../../../core/schemas';
import { SEED_COUPONS, SEED_PRODUCTS } from '../../../core/seed';
import { ShopService } from '../../../core/shopService';
import { testProviders } from '../../../core/testProvider';
import type { SecurityEvent, User } from '../../../core/types';
import { sampleOrders } from './demoOrders';
import type { ShopApi } from './types';

// ShopApi for the one-file demo, which has no server: core/ runs in the page, with the sample products, made-up orders
// and the pretend payment page. Everything lives in memory and is gone on reload. There are no real accounts: the
// sign-in page offers the two below.

const store = new MemoryStore(SEED_PRODUCTS, SEED_COUPONS);
for (const order of sampleOrders(store)) store.createOrder(order);
const shop = new ShopService(store, testProviders());

const ACCOUNTS: Record<string, User> = {
  'customer@demo.example': { id: 1, email: 'customer@demo.example', name: 'Demo customer', role: 'customer' },
  'admin@demo.example': { id: 2, email: 'admin@demo.example', name: 'Demo admin', role: 'admin' },
};

let user: User | null = null;
/** Uploaded files, kept as addresses inside this page. */
const uploads = new Map<string, string>();
const events: SecurityEvent[] = [];

/** Notes a staff change, newest first, as the server's security log does. */
const note = (kind: string, detail: string | null = null) =>
  events.unshift({ at: new Date().toISOString(), kind, email: user?.email ?? null, ip: null, detail });

/** Runs a call as the server would answer it: a failed input check becomes a message for the shopper. */
async function answer<T>(work: () => T | Promise<T>): Promise<T> {
  try {
    return await work();
  } catch (failure) {
    throw failure instanceof z.ZodError ? new ShopError(400, failure.issues[0].message) : failure;
  }
}

const noAccounts = () =>
  answer<never>(() => {
    throw new ShopError(400, 'The demo has no real accounts. This works in the real shop.');
  });

/** The pretend payment page is inside the demo, so there is nowhere else to come back from. */
const context: PaymentContext = { ip: '', urls: () => ({ returnUrl: '', cancelUrl: '' }) };

export const demoApi: ShopApi = {
  shop: async () => shop.settings(),
  products: (query = {}) => answer(() => shop.catalogue(catalogueInput.parse(query))),
  product: (slug) => answer(() => shop.product(slug)),
  quote: (items, coupon, district) =>
    answer(() => {
      const input = quoteInput.parse({ items, coupon, district });
      return shop.quote(input.items, input.coupon, input.district);
    }),
  // The puzzles still run, so the demo shows the check, but nothing here asks for one.
  captcha: async () => ({ kind: 'box', token: crypto.randomUUID(), puzzles: 8, bits: 14 }),
  placeOrder: (order) => answer(() => shop.placeOrder(orderInput.parse(order), user)),
  paymentMethods: async () => shop.paymentMethods(),
  startPayment: (token, method) => answer(() => shop.startPayment(token, method, context)),
  checkPayment: (token) => answer(() => shop.checkPayment(token)),
  finishTestPayment: (token, approve) => answer(() => shop.finishTestPayment(token, approve)),
  order: (token) => answer(() => shop.orderByToken(token)),
  myOrders: () => answer(() => shop.myOrders(user)),
  cancelOrder: (token) => answer(() => shop.cancelByCustomer(token)),

  session: async () => user,
  register: noAccounts,
  login: ({ email }) =>
    answer(() => {
      user = ACCOUNTS[email] ?? null;
      if (!user) throw new ShopError(401, 'Pick one of the demo accounts.');
      if (user.role === 'admin') note('admin signed in');
      return user;
    }),
  logout: async () => {
    user = null;
  },
  changePassword: noAccounts,
  security: async () => ({ twoStep: false, captcha: 'box', events: [...events] }),
  startTwoStep: noAccounts,
  confirmTwoStep: noAccounts,
  stopTwoStep: noAccounts,

  dashboard: (days) => answer(() => shop.dashboard(user, days)),
  saveSettings: (settings) =>
    answer(() => {
      const saved = shop.saveSettings(user, settingsInput.parse(settings));
      note('shop settings saved', saved.open ? 'shop open' : 'shop closed');
      return saved;
    }),
  coupons: () => answer(() => shop.coupons(user)),
  saveCoupon: (coupon) =>
    answer(() => {
      const input = couponInput.parse(coupon);
      shop.saveCoupon(user, input);
      note('coupon saved', `${input.code}, ${input.percentOff}% off`);
    }),
  deleteCoupon: (code) =>
    answer(() => {
      shop.deleteCoupon(user, code);
      note('coupon deleted', code);
    }),
  customers: () =>
    answer(() =>
      shop.customers(
        user,
        Object.values(ACCOUNTS).filter((account) => account.role === 'customer'),
      ),
    ),
  staff: async () =>
    Object.values(ACCOUNTS)
      .filter((account) => account.role === 'admin')
      .map(({ role: _, ...member }) => ({ ...member, twoStep: false })),
  addStaff: noAccounts,
  removeStaff: noAccounts,
  allProducts: () => answer(() => shop.allProducts(user)),
  saveProduct: (product) =>
    answer(() => {
      const saved = shop.saveProduct(user, productInput.parse(product));
      note('product saved', saved.name);
      return saved;
    }),
  allOrders: (query) => answer(() => shop.allOrders(user, orderQueryInput.parse(query))),
  moveOrder: (id, status) =>
    answer(async () => {
      const moved = await shop.moveOrder(user, id, status);
      note('order moved', `${moved.number} to ${moved.status}`);
      return moved;
    }),
  markRefunded: (id) => answer(() => shop.markRefunded(user, id)),
  uploadFile: async (file) => {
    const path = `/uploads/demo-${uploads.size + 1}.${file.name.endsWith('.glb') ? 'glb' : 'webp'}`;
    uploads.set(path, URL.createObjectURL(file));
    return path;
  },
  // The demo is one file beside its products/ and models/ folders, so sample files load relative to it.
  fileUrl: (path) => uploads.get(path) ?? path.slice(1),
};
