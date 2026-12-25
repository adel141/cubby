import { ShopError } from '../../../core/errors';
import type { ShopApi } from './types';

// ShopApi over HTTP, for the real shop. Changes are JSON from this page, as the server's forgery check expects; the
// browser adds Sec-Fetch-Site. The session is an HttpOnly cookie that scripts never see.

type Body = { json: unknown } | { file: File };
type Value = string | number | boolean | null | undefined;

const unreachable = 'The shop could not be reached. Check your connection, then try again.';
const failed = 'Something went wrong. Please try again.';

async function call<T>(method: string, path: string, body?: Body): Promise<T> {
  const init: RequestInit = { method, credentials: 'same-origin' };
  if (body && 'json' in body) {
    init.headers = { 'Content-Type': 'application/json' };
    init.body = JSON.stringify(body.json);
  } else if (body) {
    init.headers = { 'Content-Type': body.file.type || 'application/octet-stream' };
    init.body = body.file;
  }
  let response: Response;
  try {
    response = await fetch(path, init);
  } catch {
    throw new ShopError(0, unreachable);
  }
  const text = await response.text().catch(() => '');
  let answer: unknown = null;
  try {
    answer = text ? JSON.parse(text) : null;
  } catch {
    // Not JSON: a proxy's error page, for example.
  }
  if (!response.ok) {
    const failure = answer as { error?: unknown; need?: unknown } | null;
    const need = failure?.need === 'captcha' || failure?.need === 'code' ? failure.need : undefined;
    throw new ShopError(response.status, typeof failure?.error === 'string' ? failure.error : failed, need);
  }
  return answer as T;
}

const get = <T>(path: string) => call<T>('GET', path);
const post = <T>(path: string, json?: unknown) => call<T>('POST', path, json === undefined ? undefined : { json });
const put = <T>(path: string, json: unknown) => call<T>('PUT', path, { json });
const remove = <T>(path: string) => call<T>('DELETE', path);

/** "?a=1&b=2" from the values that are set. */
function query(values: Record<string, Value>) {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(values))
    if (value !== undefined && value !== null && value !== '' && value !== false) params.set(key, String(value));
  const text = params.toString();
  return text ? `?${text}` : '';
}

const part = encodeURIComponent;

export const httpApi: ShopApi = {
  shop: () => get('/api/shop'),
  products: (asked = {}) =>
    get(`/api/products${query({ search: asked.search, category: asked.category, sort: asked.sort, inStock: asked.inStock })}`),
  product: (slug) => get(`/api/products/${part(slug)}`),
  quote: (items, coupon, district) => post('/api/quote', { items, coupon, district }),
  captcha: (purpose) => get(`/api/captcha${query({ purpose })}`),
  placeOrder: (order, captcha) => post('/api/orders', { ...order, captcha }),
  paymentMethods: () => get('/api/payment-methods'),
  startPayment: (token, method) => post(`/api/orders/${part(token)}/pay`, { method }),
  checkPayment: (token) => post(`/api/orders/${part(token)}/check`),
  finishTestPayment: (token, approve) => post(`/api/test-payments/${part(token)}`, { approve }),
  order: (token) => get(`/api/orders/${part(token)}`),
  myOrders: () => get('/api/my/orders'),
  cancelOrder: (token) => post(`/api/orders/${part(token)}/cancel`),

  session: () => get('/api/session'),
  register: (input, captcha) => post('/api/account/register', { ...input, captcha }),
  login: (input, captcha) => post('/api/account/sign-in', { ...input, captcha }),
  logout: () => post('/api/account/sign-out'),
  changePassword: (current, next) => post('/api/account/password', { current, next }),
  security: () => get('/api/admin/security'),
  startTwoStep: () => post('/api/admin/two-step/start'),
  confirmTwoStep: (code) => post('/api/admin/two-step/confirm', { code }),
  stopTwoStep: (code) => post('/api/admin/two-step/stop', { code }),

  dashboard: (days) => get(`/api/admin/dashboard${query({ days })}`),
  saveSettings: (settings) => put('/api/admin/settings', settings),
  coupons: () => get('/api/admin/coupons'),
  saveCoupon: (coupon) => put('/api/admin/coupons', coupon),
  deleteCoupon: (code) => remove(`/api/admin/coupons/${part(code)}`),
  customers: () => get('/api/admin/customers'),
  staff: () => get('/api/admin/staff'),
  addStaff: (input) => post('/api/admin/staff', input),
  removeStaff: (id) => remove(`/api/admin/staff/${id}`),
  allProducts: () => get('/api/admin/products'),
  saveProduct: (product) => post('/api/admin/products', product),
  allOrders: (asked) => get(`/api/admin/orders${query({ search: asked.search, show: asked.show, page: asked.page })}`),
  moveOrder: (id, status) => post(`/api/admin/orders/${id}/status`, { status }),
  markRefunded: (id) => post(`/api/admin/orders/${id}/refunded`),
  uploadFile: async (file) => (await call<{ path: string }>('POST', '/api/admin/uploads', { file })).path,
  // Sample files are in client/public and uploads in /uploads, both served by the shop.
  fileUrl: (path) => path,
};
