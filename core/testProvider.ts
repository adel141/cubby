import type { PaymentProvider, PaymentResult, RefundOutcome, StartRequest, Started } from './payments';

/**
 * The pretend provider, for trying the shop. Its payment page is /test-payment/:token, where the shopper
 * approves or declines. No money moves. The server offers it only in development, and only without keys.
 */
export class TestProvider implements PaymentProvider {
  readonly test = true;
  private payments = new Map<string, PaymentResult & { cents: number }>();

  async start({ id, cents, orderToken }: StartRequest): Promise<Started> {
    this.payments.set(id, { status: 'pending', cents });
    return { reference: id, redirectUrl: `/test-payment/${orderToken}` };
  }

  /** The shopper's answer on the pretend page. */
  finish(reference: string, approve: boolean) {
    const payment = this.payments.get(reference);
    if (payment?.status !== 'pending') return;
    const { cents } = payment;
    this.payments.set(
      reference,
      approve ? { status: 'paid', transactionId: `TEST${reference}`, cents } : { status: 'failed', cents },
    );
  }

  async confirm(reference: string): Promise<PaymentResult> {
    return this.payments.get(reference) ?? { status: 'failed' };
  }

  async refund(): Promise<RefundOutcome> {
    return 'done';
  }
}

/** One pretend provider standing in for both bKash and Nagad. */
export const testProviders = () => {
  const test = new TestProvider();
  return { bkash: test, nagad: test };
};
