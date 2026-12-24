import seed from './seed.json';
import type { Coupon, ProductInput } from './types';

// The sample products and coupon. The server's Setup.cs fills a new database from the same seed.json,
// and the demo starts from it.

export const SEED_PRODUCTS = seed.products as ProductInput[];
export const SEED_COUPONS: Coupon[] = seed.coupons;
