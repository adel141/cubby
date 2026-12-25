import type { Category } from '../../core/types';
import type { Sort } from '../../core/schemas';

// Names the pages show. Order states and ways to pay are named in core/, as the server uses them too.

export const CATEGORY_NAMES: Record<Category, string> = {
  furniture: 'Furniture',
  lighting: 'Lighting',
  home: 'Home',
  accessories: 'Accessories',
};

export const SORT_NAMES: Record<Sort, string> = {
  featured: 'Featured',
  'price-asc': 'Price, low to high',
  'price-desc': 'Price, high to low',
  name: 'Name',
};

/** A number with its word, such as 1 order or 3 orders. */
export const counted = (count: number, one: string, many = `${one}s`) => `${count} ${count === 1 ? one : many}`;

const when = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

/** A time from the server, in the shopper's own time zone. */
export const formatWhen = (iso: string) => when.format(new Date(iso));
