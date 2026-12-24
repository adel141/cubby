import type { Order, PublicOrder } from './types';

/** An order as pages may see it. The request key, user id and payment attempts stay behind. */
export function toPublic(order: Order): PublicOrder {
  const { requestKey: _requestKey, payments, userId: _userId, ...shown } = order;
  return {
    ...shown,
    transactionId: payments.find((p) => p.transactionId && p.status !== 'refund_due')?.transactionId ?? null,
    refundsDue: payments
      .filter((p) => p.status === 'refund_due')
      .map(({ method, transactionId, amountCents }) => ({ method, transactionId, amountCents })),
  };
}
