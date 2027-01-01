using System;
using System.Collections.Generic;
using System.Linq;
using PartyPulse.Contracts.Court;

namespace PartyPulse.Court;

internal sealed record CourtBalanceChange(CourtTransactionSummary Transaction, decimal BalanceAfterGil)
{
    public DateTimeOffset Timestamp => Transaction.ConfirmedAt ?? Transaction.CreatedAt;

    public string Activity
    {
        get
        {
            var staff = Transaction.StaffDisplayName ?? Transaction.StaffCharacterName ?? "staff";
            return Transaction.TransactionType switch
            {
                "staff_settlement" => Transaction.LedgerDeltaGil < 0 ? $"Paid {staff}" : $"Collected from {staff}",
                "accountant_finalize" => Transaction.LedgerDeltaGil < 0 ? "Returned to club" : "Reimbursement",
                "accountant_prepay" when BalanceAfterGil <= 0 => "Reimbursement",
                "accountant_prepay" when BalanceAfterGil < Transaction.LedgerDeltaGil => "Reimbursement + top-up",
                "accountant_prepay" => "Club top-up",
                _ => "Balance adjustment"
            };
        }
    }
}

internal sealed record CourtAccountantHistory(
    IReadOnlyList<CourtBalanceChange> Rows,
    bool IsReconciled,
    decimal PeakFundsNeededGil,
    DateTimeOffset? PeakAt,
    decimal LargestBalanceMagnitudeGil)
{
    public static CourtAccountantHistory Build(
        CourtAccountantSummary account,
        IReadOnlyList<CourtTransactionSummary> transactions)
    {
        // The balance changes on confirmation. Creation snapshots can predate other settlements.
        var changes = transactions
            .Where(t => t.AccountantAccountId == account.AccountantAccountId &&
                        t.Status == "confirmed" && t.LedgerDeltaGil != 0)
            .OrderByDescending(t => t.ConfirmedAt ?? t.CreatedAt)
            .ThenByDescending(t => t.TransactionId)
            .ToArray();

        var rows = new CourtBalanceChange[changes.Length];
        decimal balance = 0, largestMagnitude = 0, staffShortfall = 0, peak = 0;
        DateTimeOffset? peakAt = null;
        for (var i = changes.Length - 1; i >= 0; i--)
        {
            var transaction = changes[i];
            balance += transaction.LedgerDeltaGil;
            largestMagnitude = Math.Max(largestMagnitude, Math.Abs(balance));
            rows[i] = new CourtBalanceChange(transaction, balance);

            // How much starting gil would have covered staff payments until the next
            // club transfer? Collections can fund later payouts, but not earlier ones.
            if (CourtAccountantPayments.IsAccountantPayment(transaction))
                staffShortfall = 0;
            else if (transaction.TransactionType == "staff_settlement")
            {
                staffShortfall -= transaction.LedgerDeltaGil;
                if (staffShortfall > peak)
                {
                    peak = staffShortfall;
                    peakAt = rows[i].Timestamp;
                }
            }
        }

        return new(rows, balance == account.StandingBalanceGil, peak, peakAt, largestMagnitude);
    }
}
