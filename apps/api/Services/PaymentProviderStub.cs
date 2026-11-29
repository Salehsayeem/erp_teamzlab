using Erp.Api.Interfaces;

namespace Erp.Api.Services;

// Q-F4 (ratified): the authorized provider-interface stub — the full outcome state machine
// (Submitted/Accepted/Rejected/Settled/Returned/Unknown) with idempotent external references
// minted by the release flow. The stub resolves synchronously from the request hint so the
// Unknown/rejected semantics (the hard part) land now; a real integration swaps this ONE
// adapter and keeps the release flow, state machine and references untouched.
public sealed class PaymentProviderStub : IPaymentProvider
{
    public PaymentInstructionStatus Submit(string proposalId, string invoiceId, string externalRef, string? outcomeHint) =>
        outcomeHint?.Trim() switch
        {
            null => PaymentInstructionStatus.Settled, // happy path: a release settles by default
            "Submitted" => PaymentInstructionStatus.Submitted, // in flight — stays pending
            "Accepted" => PaymentInstructionStatus.Accepted, // acked, not yet settled
            "Rejected" => PaymentInstructionStatus.Rejected,
            "Settled" => PaymentInstructionStatus.Settled,
            "Returned" => PaymentInstructionStatus.Returned,
            "Unknown" => PaymentInstructionStatus.Unknown, // pending investigation, never auto-paid
            _ => PaymentInstructionStatus.Unknown, // the adapter fail-closes to Unknown, never to Settled
        };
}
