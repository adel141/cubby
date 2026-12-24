import type { OrderStatus } from './types';

// The order states of diagram 07. Every change of state is recorded with its time, by ShopService only.

/** Where each state may go next. */
export const NEXT_STATUS: Record<OrderStatus, readonly OrderStatus[]> = {
  awaiting_payment: ['placed', 'cancelled'],
  placed: ['packed', 'cancelled'],
  packed: ['shipped', 'cancelled'],
  shipped: ['delivered'],
  delivered: [],
  cancelled: [],
};

export const canMove = (from: OrderStatus, to: OrderStatus) => NEXT_STATUS[from].includes(to);

/** The moves staff make by hand. A payment, or the shopper choosing cash, is what places an order. */
export const staffMoves = (status: OrderStatus): OrderStatus[] => NEXT_STATUS[status].filter((next) => next !== 'placed');

/** Shoppers may cancel until the order is packed. */
export const shopperCanCancel = (status: OrderStatus) => status === 'awaiting_payment' || status === 'placed';

export const STATUS_NAMES: Record<OrderStatus, string> = {
  awaiting_payment: 'Waiting for payment',
  placed: 'Placed',
  packed: 'Packed',
  shipped: 'Shipped',
  delivered: 'Delivered',
  cancelled: 'Cancelled',
};

/** The way an order goes when nothing goes wrong. */
export const HAPPY_PATH: readonly OrderStatus[] = ['placed', 'packed', 'shipped', 'delivered'];
