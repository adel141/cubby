using System.Collections.Concurrent;

namespace Cubby.Payments;

/// <summary>
/// The pretend provider, for trying the shop. Its payment page is /test-payment/:token, where the shopper approves
/// or declines. No money moves. Providers.cs offers it only in development, and only for a provider without keys.
/// core/testProvider.ts is the demo's copy.
/// </summary>
public sealed class TestProvider : IPaymentProvider
{
    private readonly ConcurrentDictionary<string, PaymentResult> payments = new(StringComparer.Ordinal);

    public bool Test => true;

    public Task<Started> Start(StartRequest request, CancellationToken cancel = default)
    {
        payments[request.Id] = PaymentResult.Pending with { Cents = request.Cents };
        return Task.FromResult(new Started(request.Id, $"/test-payment/{request.OrderToken}"));
    }

    /// <summary>The shopper's answer on the pretend page. Only a payment that still waits changes.</summary>
    public void Finish(string reference, bool approve)
    {
        if (!payments.TryGetValue(reference, out var payment) || payment.State != PaymentState.Pending) return;
        var finished = approve ? PaymentResult.Paid($"TEST{reference}", payment.Cents) : PaymentResult.Failed with { Cents = payment.Cents };
        payments.TryUpdate(reference, finished, payment);
    }

    /// <summary>A payment this provider does not know, such as one from before a restart, has failed.</summary>
    public Task<PaymentResult> Confirm(string reference, ReturnHint hint, CancellationToken cancel = default) =>
        Task.FromResult(payments.TryGetValue(reference, out var payment) ? payment : PaymentResult.Failed);

    public Task<RefundOutcome> Refund(RefundRequest request, CancellationToken cancel = default) => Task.FromResult(RefundOutcome.Done);
}
