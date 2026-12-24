using Cubby.Shop;

namespace Cubby.Payments;

// A provider starts a payment on its own page, says whether the money arrived, and sends money back.
// core/payments.ts is the demo's copy. To add a provider, such as cards, see "Add a provider" in the guide.

/// <summary>The attempt's id is also sent to the provider as the invoice number.</summary>
public sealed record StartRequest(
    string Id,
    string OrderToken,
    long Cents,
    Address Customer,
    string Email,
    string Ip,
    string ReturnUrl,
    string CancelUrl);

/// <summary>The provider's reference for the payment, and its payment page.</summary>
public sealed record Started(string Reference, string RedirectUrl);

public enum PaymentState { Pending, Failed, Paid }

public sealed record PaymentResult(PaymentState State, string? TransactionId = null, long Cents = 0)
{
    public static readonly PaymentResult Pending = new(PaymentState.Pending);
    public static readonly PaymentResult Failed = new(PaymentState.Failed);

    public static PaymentResult Paid(string transactionId, long cents) => new(PaymentState.Paid, transactionId, cents);
}

/// <summary>What the return address said, if it named this attempt. Only a hint: Confirm asks the provider.</summary>
public enum ReturnHint { None, Success, Failed }

/// <summary>Manual means staff send the money back themselves and then mark it refunded.</summary>
public enum RefundOutcome { Done, Manual }

public sealed record RefundRequest(string? Reference, string? TransactionId, long Cents);

public interface IPaymentProvider
{
    /// <summary>The pretend provider: no money moves.</summary>
    bool Test { get; }

    Task<Started> Start(StartRequest request, CancellationToken cancel = default);

    /// <summary>Asks the provider. bKash takes the money here, and only when the hint is Success.</summary>
    Task<PaymentResult> Confirm(string reference, ReturnHint hint, CancellationToken cancel = default);

    Task<RefundOutcome> Refund(RefundRequest request, CancellationToken cancel = default);
}

/// <summary>Where providers send shoppers back to, worked out from the request.</summary>
public sealed record PaymentContext(string Ip, Func<string, (string ReturnUrl, string CancelUrl)> Urls);

/// <summary>A provider answered, but not with what was asked for. The message goes to the log, so it never holds a key or token.</summary>
public sealed class ProviderException(string message) : Exception(message);
