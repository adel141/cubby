/**
 * An expected failure, such as an empty cart or a sold-out colour. Its message is shown to shoppers,
 * so write it for them. `need` asks the page for a robot check or a code from the phone.
 */
export class ShopError extends Error {
  readonly status: number;
  readonly need?: 'captcha' | 'code';

  constructor(status: number, message: string, need?: 'captcha' | 'code') {
    super(message);
    this.status = status;
    this.need = need;
    this.name = 'ShopError';
  }
}
