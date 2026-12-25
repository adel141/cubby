// The shapes the pages, the demo and the tests share. server/Shop/Types.cs has the same shapes in C#,
// and the server sends them as JSON with these names.

export const CATEGORIES = ['furniture', 'lighting', 'home', 'accessories'] as const;
export type Category = (typeof CATEGORIES)[number];

/** Ways to pay on the provider's own page. Cash on delivery is always offered besides. */
export const ONLINE_METHODS = ['bkash', 'nagad'] as const;
export type OnlineMethod = (typeof ONLINE_METHODS)[number];
export type PaymentMethod = OnlineMethod | 'cash_on_delivery';
export const PAYMENT_METHODS: readonly PaymentMethod[] = [...ONLINE_METHODS, 'cash_on_delivery'];

export const METHOD_NAMES: Record<PaymentMethod, string> = {
  bkash: 'bKash',
  nagad: 'Nagad',
  cash_on_delivery: 'Cash on delivery',
};

export const ORDER_STATUSES = ['awaiting_payment', 'placed', 'packed', 'shipped', 'delivered', 'cancelled'] as const;
export type OrderStatus = (typeof ORDER_STATUSES)[number];
export type PaymentStatus = 'unpaid' | 'paid' | 'refunded';
/** Each try at paying is its own attempt, so failed and repeated payments are never lost. */
export type AttemptStatus = 'open' | 'paid' | 'failed' | 'refund_due' | 'refunded';
export type Role = 'customer' | 'admin';

/** Money is always a whole number of poisha, 100 to the taka, in fields ending Cents. */
export interface Variant {
  id: number;
  name: string;
  color: string;
  /** Square pictures, the plain front view first. */
  images: string[];
  stock: number;
}

export interface Product {
  id: number;
  slug: string;
  name: string;
  category: Category;
  description: string;
  details: string[];
  priceCents: number;
  featured: boolean;
  active: boolean;
  /** One .glb file, or null for pictures only. */
  model: string | null;
  variants: Variant[];
}

/** A product as staff save it: new products and new colours have no id yet. */
export type ProductInput = Omit<Product, 'id' | 'variants'> & {
  id?: number;
  variants: (Omit<Variant, 'id'> & { id?: number })[];
};

export interface CartItem {
  variantId: number;
  qty: number;
}

export interface QuoteLine {
  variantId: number;
  qty: number;
  productSlug: string;
  name: string;
  variantName: string;
  image: string;
  unitCents: number;
  lineCents: number;
  stock: number;
}

/** A cart priced from the stored catalogue. Problems stop the checkout and say why. */
export interface Quote {
  lines: QuoteLine[];
  subtotalCents: number;
  discountCents: number;
  shippingCents: number;
  totalCents: number;
  couponCode: string | null;
  problems: string[];
  couponMessage: string | null;
}

export interface Coupon {
  code: string;
  percentOff: number;
  minSubtotalCents: number;
}

export interface CouponUse extends Coupon {
  orders: number;
}

export interface Address {
  name: string;
  phone: string;
  line1: string;
  area: string;
  district: string;
}

/** Name and price are copied at purchase, so later product edits never change an old order. */
export interface OrderLine {
  variantId: number;
  productSlug: string;
  name: string;
  variantName: string;
  unitCents: number;
  qty: number;
}

export interface OrderEvent {
  status: OrderStatus;
  at: string;
}

export interface PaymentAttempt {
  id: string;
  method: OnlineMethod;
  reference: string | null;
  transactionId: string | null;
  amountCents: number;
  status: AttemptStatus;
  createdAt: string;
}

export interface Order {
  id: number;
  number: string;
  /** The secret in the order's address. Whoever has it can see and cancel the order. */
  token: string;
  /** Made by the shopper's browser, so a doubled request places one order. Never leaves the server. */
  requestKey: string;
  userId: number | null;
  email: string;
  address: Address;
  lines: OrderLine[];
  events: OrderEvent[];
  subtotalCents: number;
  discountCents: number;
  shippingCents: number;
  totalCents: number;
  couponCode: string | null;
  paymentMethod: PaymentMethod;
  paymentStatus: PaymentStatus;
  payments: PaymentAttempt[];
  status: OrderStatus;
  createdAt: string;
}

export type NewOrder = Omit<Order, 'id' | 'number'>;

export interface RefundDue {
  method: OnlineMethod;
  transactionId: string | null;
  amountCents: number;
}

/** What shoppers and staff are shown of an order: no request key, user id or payment details. */
export type PublicOrder = Omit<Order, 'requestKey' | 'payments' | 'userId'> & {
  transactionId: string | null;
  refundsDue: RefundDue[];
};

/** Everything on the Shop settings page. Anyone can read it, so it never holds a secret. */
export interface ShopSettings {
  name: string;
  open: boolean;
  notice: string;
  phone: string;
  email: string;
  insideDhakaCents: number;
  outsideDhakaCents: number;
  freeFromCents: number;
  maxQtyPerLine: number;
  lowStockFrom: number;
  paymentMethods: PaymentMethod[];
}

export interface MethodOption {
  method: PaymentMethod;
  /** The pretend provider: no money moves. */
  test: boolean;
}

export interface User {
  id: number;
  email: string;
  name: string;
  role: Role;
}

export interface Totals {
  orders: number;
  salesCents: number;
}

export interface DaySales extends Totals {
  /** A day in Bangladesh, as 2026-01-31. */
  date: string;
}

export interface BestSeller {
  slug: string;
  name: string;
  qty: number;
  salesCents: number;
}

export interface LowStock {
  productId: number;
  product: string;
  variant: string;
  stock: number;
}

/** Real numbers only. Sales are orders that were not cancelled and are not waiting for payment. */
export interface Dashboard extends Totals {
  before: Totals;
  days: DaySales[];
  statuses: { status: OrderStatus; orders: number }[];
  methods: ({ method: PaymentMethod } & Totals)[];
  bestSellers: BestSeller[];
  toSend: number;
  refundsDue: number;
  lowStock: LowStock[];
  latest: PublicOrder[];
}

export interface Customer {
  email: string;
  name: string;
  phone: string | null;
  hasAccount: boolean;
  orders: number;
  spentCents: number;
  lastOrderAt: string | null;
}

export interface OrderPage {
  orders: PublicOrder[];
  total: number;
}

export interface StaffMember {
  id: number;
  email: string;
  name: string;
  twoStep: boolean;
}

export interface SecurityEvent {
  at: string;
  kind: string;
  email: string | null;
  ip: string | null;
  detail: string | null;
}

export interface SecurityInfo {
  twoStep: boolean;
  captcha: 'box' | 'turnstile';
  events: SecurityEvent[];
}

export type CaptchaPurpose = 'checkout' | 'register' | 'sign-in';

/** "I am not a robot": puzzles for the shop's own check, or Cloudflare Turnstile when the server has its keys. */
export type Challenge =
  | { kind: 'box'; token: string; puzzles: number; bits: number }
  | { kind: 'turnstile'; siteKey: string };

export interface TwoStepOffer {
  secret: string;
  /** A QR code for the authenticator app, as an image address. */
  picture: string;
}
