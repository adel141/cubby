import { httpApi } from './http';
import type { ShopApi } from './types';

/** What every page calls. */
export const api: ShopApi = httpApi;
