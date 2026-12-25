import { useState } from 'react';
import { useNavigate, useParams } from 'react-router';
import { formatMoney } from '../../../core/config';
import { METHOD_NAMES } from '../../../core/types';
import { api } from '../api';
import { EmptyPanel, Loading, Problem } from '../components/Pieces';
import { errorText, useLoad } from '../state/load';
import { useTitle } from '../state/shop';

/**
 * The pretend provider's page, for trying the shop without keys. No money moves. The server finishes a payment here
 * only with the pretend provider, so in production there is nothing to finish.
 */
export function TestPayment() {
  useTitle('Test payment');
  const { token = '' } = useParams();
  const navigate = useNavigate();
  const { data: order, error } = useLoad(() => api.order(token), [token]);
  const [problem, setProblem] = useState<string | null>(null);

  if (error)
    return (
      <EmptyPanel title="Order not found">
        <p>{error}</p>
      </EmptyPanel>
    );
  if (!order) return <Loading />;

  const method = METHOD_NAMES[order.paymentMethod];
  const finish = (approve: boolean) => () =>
    api.finishTestPayment(token, approve).then(
      () => navigate(`/order/${token}?from=payment`, { replace: true }),
      (failure: unknown) => setProblem(errorText(failure)),
    );

  return (
    <section className="panel empty deep">
      <h1>Pretend {method} payment</h1>
      <p>
        In the live shop, {method} opens here and asks you to approve {formatMoney(order.totalCents)}. This page only
        pretends. No money moves.
      </p>
      <Problem>{problem}</Problem>
      <div className="buttons">
        <button type="button" onClick={finish(true)}>
          Approve {formatMoney(order.totalCents)}
        </button>
        <button type="button" className="quiet" onClick={finish(false)}>
          Decline
        </button>
      </div>
    </section>
  );
}
