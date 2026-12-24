import { HOME_DISTRICT, formatMoney } from './config';
import type { CartItem, Coupon, Product, Quote, QuoteLine, ShopSettings } from './types';

/**
 * Prices a cart from the stored catalogue, never from prices a page sends. Rules.PriceCart on the server does the same.
 * Lines of the same colour are added together. Problems are written for shoppers and stop the checkout.
 */
export function priceCart(
  items: CartItem[],
  products: Product[],
  code: string | null,
  coupon: Coupon | undefined,
  district: string | null,
  settings: ShopSettings,
): Quote {
  const wanted = new Map<number, number>();
  for (const { variantId, qty } of items) wanted.set(variantId, (wanted.get(variantId) ?? 0) + qty);

  const lines: QuoteLine[] = [];
  const problems: string[] = [];
  if (!settings.open) problems.push('The shop is not taking new orders right now. Please come back later.');

  for (const [variantId, qty] of wanted) {
    const product = products.find((p) => p.active && p.variants.some((v) => v.id === variantId));
    const variant = product?.variants.find((v) => v.id === variantId);
    if (!product || !variant) {
      problems.push('An item in your cart is no longer sold and was left out.');
      continue;
    }
    const label = `${product.name} in ${variant.name}`;
    if (variant.stock === 0) problems.push(`${label} is sold out.`);
    else if (qty > variant.stock) problems.push(`Only ${variant.stock} of ${label} left.`);
    if (qty > settings.maxQtyPerLine) problems.push(`You can buy up to ${settings.maxQtyPerLine} of ${label}.`);
    lines.push({
      variantId,
      qty,
      productSlug: product.slug,
      name: product.name,
      variantName: variant.name,
      image: variant.images[0],
      unitCents: product.priceCents,
      lineCents: product.priceCents * qty,
      stock: variant.stock,
    });
  }

  const subtotalCents = lines.reduce((sum, line) => sum + line.lineCents, 0);
  let discountCents = 0;
  let couponCode: string | null = null;
  let couponMessage: string | null = null;
  if (code) {
    if (!coupon) couponMessage = 'That code is not valid.';
    else if (subtotalCents < coupon.minSubtotalCents)
      couponMessage = `${coupon.code} needs a subtotal of ${formatMoney(coupon.minSubtotalCents)}.`;
    else {
      discountCents = Math.round((subtotalCents * coupon.percentOff) / 100);
      couponCode = coupon.code;
    }
  }

  const afterDiscount = subtotalCents - discountCents;
  const shippingCents =
    lines.length === 0 || afterDiscount >= settings.freeFromCents
      ? 0
      : !district || district === HOME_DISTRICT
        ? settings.insideDhakaCents
        : settings.outsideDhakaCents;

  return {
    lines,
    subtotalCents,
    discountCents,
    shippingCents,
    totalCents: afterDiscount + shippingCents,
    couponCode,
    problems,
    couponMessage,
  };
}
