import { z } from 'zod';
import { DISTRICTS } from './config';
import { CATEGORIES, ONLINE_METHODS, ORDER_STATUSES } from './types';

// Checks for everything that comes in from a page. server/Shop/Inputs.cs makes the same checks with the same
// messages; these are for the demo, which has no server. The messages are shown to shoppers.

/** For fields a page always sends correctly: only a changed page or a script gets this. */
const unreadable = 'Something in the form could not be read. Reload the page and try again.';
const cartUnreadable = 'Your cart could not be read. Please reload the page.';

const text = (label: string, max = 120) =>
  z.string().trim().min(1, `${label} is required.`).max(max, `${label} is too long.`);

const optionalText = (label: string, max: number) => z.string().trim().max(max, `${label} is too long.`);

const between = (label: string, min: number, max: number) => {
  const message = `${label} must be between ${min} and ${max.toLocaleString('en-US')}.`;
  return z.int(message).min(min, message).max(max, message);
};

export const email = z
  .string('Enter a valid email address.')
  .trim()
  .toLowerCase()
  .max(200, 'Enter a valid email address.')
  .pipe(z.email('Enter a valid email address.'));

export const cartItems = z
  .array(
    z.object({
      variantId: z.int(cartUnreadable).positive(cartUnreadable),
      qty: z.int(cartUnreadable).min(1, cartUnreadable).max(99, cartUnreadable),
    }),
    cartUnreadable,
  )
  .max(50, cartUnreadable);

const couponCode = z
  .string('That code is not valid.')
  .trim()
  .toUpperCase()
  .max(40, 'That code is not valid.')
  .nullish()
  .transform((code) => code || null);

const district = z.enum(DISTRICTS, 'Choose a district.');

/** A Bangladeshi mobile number. Spaces, dashes and +88 are dropped, so 01712-345678 and +8801712345678 both work. */
export const phone = z
  .string()
  .transform((value) => value.replace(/[\s-]/g, '').replace(/^\+?88/, ''))
  .pipe(z.string().regex(/^01[3-9]\d{8}$/, 'Enter a Bangladeshi mobile number, such as 01712 345678.'));

export const paymentMethod = z.enum([...ONLINE_METHODS, 'cash_on_delivery'], 'Choose how to pay.');

export const quoteInput = z.object({
  items: cartItems,
  coupon: couponCode,
  district: district.nullish().transform((value) => value ?? null),
});

export const orderInput = z.object({
  items: cartItems.min(1, 'Your cart is empty.'),
  coupon: couponCode,
  email,
  address: z.object({
    name: text('Name'),
    phone,
    line1: text('Address'),
    area: text('Area'),
    district,
  }),
  paymentMethod,
  requestKey: z.uuid('Please reload the page and try again.'),
});

export const payInput = z.object({ method: paymentMethod });

export const registerInput = z.object({
  name: text('Name'),
  email,
  password: z
    .string()
    .min(10, 'Use at least 10 characters for the password.')
    .max(200, 'Use at most 200 characters for the password.'),
});

export const signInInput = z.object({
  email,
  password: z.string().min(1, 'Enter your password.').max(200, 'Use at most 200 characters for the password.'),
});

export const productInput = z.object({
  id: z.int(unreadable).positive(unreadable).optional(),
  slug: z
    .string()
    .trim()
    .regex(/^[a-z0-9]+(-[a-z0-9]+)*$/, 'Web address can use small letters, numbers and dashes.')
    .max(80, 'Web address is too long.'),
  name: text('Name'),
  category: z.enum(CATEGORIES, 'Choose a category.'),
  description: text('Description', 1000),
  details: z.array(text('Detail', 200)).max(10, 'Add at most 10 details.'),
  priceCents: z.int('Price must be above zero.').min(1, 'Price must be above zero.').max(10_000_000, 'Price must be at most ৳1,00,000.'),
  featured: z.boolean(unreadable),
  active: z.boolean(unreadable),
  model: z
    .string()
    .regex(/^\/(models|uploads)\/[\w-]+\.glb$/, 'That 3D model address is not valid.')
    .nullable()
    .default(null),
  variants: z
    .array(
      z.object({
        id: z.int(unreadable).positive(unreadable).optional(),
        name: text('Colour name', 40),
        color: z.string().regex(/^#[0-9a-f]{6}$/i, 'Pick a colour.'),
        images: z
          .array(z.string().regex(/^\/(products|uploads)\/[\w-]+\.(webp|jpg|png)$/, 'That picture address is not valid.'))
          .min(1, 'Add a picture for each colour.')
          .max(8, 'Add at most 8 pictures for each colour.'),
        stock: z.int('Stock cannot be negative.').min(0, 'Stock cannot be negative.').max(100_000, 'Stock must be at most 100,000.'),
      }),
    )
    .min(1, 'Add at least one colour.')
    .max(12, 'Add at most 12 colours.'),
});

const deliveryMessage = 'Delivery amounts must be between ৳0 and ৳1,00,000.';
const deliveryCents = z.int(deliveryMessage).min(0, deliveryMessage).max(10_000_000, deliveryMessage);

/** A new setting needs a check here and in SettingsInput in server/Shop/Inputs.cs. */
export const settingsInput = z.object({
  name: text('Shop name', 40),
  open: z.boolean(unreadable),
  notice: optionalText('Notice', 160),
  phone: optionalText('Phone number', 40),
  email: z.union([z.literal(''), email], 'Enter a valid email address.'),
  insideDhakaCents: deliveryCents,
  outsideDhakaCents: deliveryCents,
  freeFromCents: deliveryCents,
  maxQtyPerLine: between('The most of one item', 1, 99),
  lowStockFrom: between('Low stock', 0, 1000),
  paymentMethods: z.array(paymentMethod).min(1, 'Keep at least one way to pay.'),
});

const smallestOrderMessage = 'The smallest order must be between ৳0 and ৳10,00,000.';

export const couponInput = z.object({
  code: z
    .string()
    .trim()
    .toUpperCase()
    .regex(/^[A-Z0-9]{3,20}$/, 'A code has 3 to 20 letters and numbers.'),
  percentOff: between('The discount', 1, 100),
  minSubtotalCents: z.int(smallestOrderMessage).min(0, smallestOrderMessage).max(100_000_000, smallestOrderMessage),
});

export const ORDER_SHOWS = ['all', 'to_send', 'refunds', ...ORDER_STATUSES] as const;

export const orderQueryInput = z.object({
  search: z.string().trim().max(100, 'That search is too long.').default(''),
  show: z.enum(ORDER_SHOWS, unreadable).default('all'),
  page: z.int(unreadable).min(1, unreadable).default(1),
});

export const moveInput = z.object({ status: z.enum(['packed', 'shipped', 'delivered', 'cancelled'], unreadable) });

export const SORTS = ['featured', 'price-asc', 'price-desc', 'name'] as const;

export const catalogueInput = z.object({
  search: z.string().trim().max(100, 'That search is too long.').optional(),
  category: z.enum(CATEGORIES, unreadable).optional(),
  sort: z.enum(SORTS, unreadable).default('featured'),
  inStock: z.boolean(unreadable).default(false),
});

export type OrderInput = z.infer<typeof orderInput>;
export type CatalogueQuery = z.infer<typeof catalogueInput>;
export type OrderQuery = z.infer<typeof orderQueryInput>;
export type OrderShow = (typeof ORDER_SHOWS)[number];
export type Sort = (typeof SORTS)[number];
