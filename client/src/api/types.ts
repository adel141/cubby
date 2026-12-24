import type { CatalogueQuery, OrderQuery } from '../../../core/schemas';
import type {
  Address,
  CaptchaPurpose,
  CartItem,
  Challenge,
  Coupon,
  CouponUse,
  Customer,
  Dashboard,
  MethodOption,
  OrderPage,
  OrderStatus,
  PaymentMethod,
  Product,
  ProductInput,
  PublicOrder,
  Quote,
  SecurityInfo,
  ShopSettings,
  StaffMember,
  TwoStepOffer,
  User,
} from '../../../core/types';

/** The answer to a robot check, or null when the server has not asked for one. */
export type CaptchaAnswer = string | null;

export interface OrderRequest {
  items: CartItem[];
  coupon: string | null;
  email: string;
  address: Address;
  paymentMethod: PaymentMethod;
  /** Made once per checkout, so a doubled request places one order. */
  requestKey: string;
}

export interface Credentials {
  email: string;
  password: string;
  /** The six digits from the authenticator app, once the server asks for them. */
  code?: string;
}

export interface Registration {
  name: string;
  email: string;
  password: string;
}

export interface NewStaff {
  name: string;
  email: string;
  password: string;
  /** The password of whoever adds them. */
  current: string;
}

/**
 * Everything the pages ask of the shop. http.ts asks the server; demo.ts runs core/ in the browser.
 * Failures throw ShopError, whose message is written for shoppers, and whose `need` asks for a robot check or a code.
 */
export interface ShopApi {
  shop(): Promise<ShopSettings>;
  products(query?: Partial<CatalogueQuery>): Promise<Product[]>;
  product(slug: string): Promise<Product>;
  quote(items: CartItem[], coupon: string | null, district: string | null): Promise<Quote>;
  captcha(purpose: CaptchaPurpose): Promise<Challenge>;
  placeOrder(order: OrderRequest, captcha: CaptchaAnswer): Promise<PublicOrder>;
  paymentMethods(): Promise<MethodOption[]>;
  startPayment(token: string, method: PaymentMethod): Promise<{ redirectUrl: string }>;
  checkPayment(token: string): Promise<PublicOrder>;
  finishTestPayment(token: string, approve: boolean): Promise<PublicOrder>;
  order(token: string): Promise<PublicOrder>;
  myOrders(): Promise<PublicOrder[]>;
  cancelOrder(token: string): Promise<PublicOrder>;

  session(): Promise<User | null>;
  register(input: Registration, captcha: CaptchaAnswer): Promise<User>;
  login(input: Credentials, captcha: CaptchaAnswer): Promise<User>;
  logout(): Promise<void>;
  changePassword(current: string, next: string): Promise<void>;
  security(): Promise<SecurityInfo>;
  startTwoStep(): Promise<TwoStepOffer>;
  confirmTwoStep(code: string): Promise<void>;
  stopTwoStep(code: string): Promise<void>;

  dashboard(days: number): Promise<Dashboard>;
  saveSettings(settings: ShopSettings): Promise<ShopSettings>;
  coupons(): Promise<CouponUse[]>;
  saveCoupon(coupon: Coupon): Promise<void>;
  deleteCoupon(code: string): Promise<void>;
  customers(): Promise<Customer[]>;
  staff(): Promise<StaffMember[]>;
  addStaff(input: NewStaff): Promise<StaffMember>;
  removeStaff(id: number): Promise<void>;
  allProducts(): Promise<Product[]>;
  saveProduct(product: ProductInput): Promise<Product>;
  allOrders(query: OrderQuery): Promise<OrderPage>;
  moveOrder(id: number, status: OrderStatus): Promise<PublicOrder>;
  markRefunded(id: number): Promise<PublicOrder>;
  /** Saves a picture or a 3D model and returns its address. */
  uploadFile(file: File): Promise<string>;
  /** Where to load a stored file from. The demo keeps uploads in the browser. */
  fileUrl(path: string): string;
}
