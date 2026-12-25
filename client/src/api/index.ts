import { httpApi } from './http';
import type { ShopApi } from './types';

/**
 * True in the one-file demo (`npm run build:demo`), which runs the shop rules from core/ in the page with samples.
 * Vite fixes it when it builds, so the real shop carries none of the demo, and the demo none of the server calls.
 */
export const DEMO = import.meta.env.MODE === 'demo';

/** What every page calls. */
export const api: ShopApi = import.meta.env.MODE === 'demo' ? (await import('./demo')).demoApi : httpApi;
