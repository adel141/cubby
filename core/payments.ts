import type { Address } from './types';

// The demo's copy of IPaymentProvider in server/Payments/. A provider starts a payment on its own page,
// says whether the money arrived, and sends money back.

export interface StartRequest {
  /** The attempt's id, also sent to the provider as the invoice number. */
  id: string;
  orderToken: string;
  cents: number;
  customer: Address & { email: string; ip: string };
  returnUrl: string;
  cancelUrl: string;
}

export interface Started {
  reference: string;
  /** The provider's payment page, or the pretend one. */
  redirectUrl: string;
}

export type PaymentResult =
  | { status: 'pending' }
  | { status: 'failed' }
  | { status: 'paid'; transactionId: string; cents: number };

/** What the return address said, if it named this attempt. Only a hint: confirm asks the provider. */
export type ReturnHint = 'success' | 'failed' | null;

/** 'manual' means staff send the money back themselves and then mark it refunded. */
export type RefundOutcome = 'done' | 'manual';

export interface RefundRequest {
  reference: string | null;
  transactionId: string | null;
  cents: number;
}

export interface PaymentProvider {
  readonly test: boolean;
  start(request: StartRequest): Promise<Started>;
  confirm(reference: string, hint: ReturnHint): Promise<PaymentResult>;
  refund(request: RefundRequest): Promise<RefundOutcome>;
}

/** Where providers send shoppers back to, worked out from the request. */
export interface PaymentContext {
  ip: string;
  urls(orderToken: string): { returnUrl: string; cancelUrl: string };
}
