using System;
using System.Linq;
using PartyPulse.Contracts.Court;

namespace PartyPulse.Court;

internal readonly record struct CourtAccountantPrepay(
    long ReimbursementGil,
    long PrepayGil,
    long TradeAmountGil,
    long BalanceAfterGil)
{
    public long TopUpGil => PrepayGil - ReimbursementGil;
}

internal static class CourtAccountantPayments
{
    public static string DescribeBalance(decimal balanceGil) => balanceGil switch
    {
        < 0 => $"Club owes the accountant {-balanceGil:N0} gil",
        > 0 => $"Accountant holds {balanceGil:N0} gil for the club",
        _ => "Court balance settled"
    };

    public static string DescribeTrade(string direction, decimal amountGil) => direction switch
    {
        "finance_to_accountant" => $"Club pays the accountant {amountGil:N0} gil",
        "accountant_to_finance" => $"Accountant returns {amountGil:N0} gil to the club",
        _ => $"Trade amount {amountGil:N0} gil"
    };

    public static bool TryPreview(CourtAccountantSummary account, int targetGil, out CourtAccountantPrepay preview)
    {
        preview = default;
        if (targetGil < 0)
            return false;

        // A top-up can only increase the balance. The server adds salary to the trade separately.
        var reimbursement = Math.Max(0m, -(decimal)account.StandingBalanceGil);
        var prepay = Math.Max(0m, (decimal)targetGil - account.StandingBalanceGil);
        var trade = prepay + account.UnpaidSalaryGil;
        if (prepay > long.MaxValue || trade > long.MaxValue || trade < 0)
            return false;

        preview = new((long)reimbursement, (long)prepay, (long)trade, Math.Max(account.StandingBalanceGil, targetGil));
        return true;
    }

    public static bool IsAccountantPayment(CourtTransactionSummary transaction) =>
        transaction.TransactionType is "accountant_prepay" or "accountant_finalize";

    public static bool IsPendingFor(CourtTransactionSummary transaction, long accountId) =>
        transaction.AccountantAccountId == accountId &&
        transaction.Status == "pending" &&
        IsAccountantPayment(transaction);

    public static CourtAccountantSummary? FirstPendingAccount(CourtManagementViewResponse view)
    {
        foreach (var transaction in view.Transactions)
        {
            if (transaction.Status != "pending" || !IsAccountantPayment(transaction))
                continue;

            foreach (var account in view.AccountantAccounts)
                if (account.AccountantAccountId == transaction.AccountantAccountId)
                    return account;
        }

        return null;
    }

    public static bool CanCreate(CourtManagementViewResponse current, CourtAccountantSummary expected) =>
        current.AccountantAccounts.Contains(expected) &&
        !current.Transactions.Any(transaction => IsPendingFor(transaction, expected.AccountantAccountId));

    public static bool IsStaleFinalization(CourtTransactionSummary transaction, CourtAccountantSummary? account) =>
        transaction.TransactionType == "accountant_finalize" &&
        transaction.Status == "pending" &&
        account is not null &&
        transaction.StandingBalanceBeforeGil != account.StandingBalanceGil;

    public static bool CanStartTrade(
        CourtTransactionSummary payment,
        CourtManagementViewResponse? previous,
        CourtManagementViewResponse current)
    {
        var before = previous?.AccountantAccounts.FirstOrDefault(a => a.AccountantAccountId == payment.AccountantAccountId);
        var account = current.AccountantAccounts.FirstOrDefault(a => a.AccountantAccountId == payment.AccountantAccountId);
        var latest = current.Transactions.FirstOrDefault(t => t.TransactionId == payment.TransactionId);
        return account is not null &&
               latest is { CanExecuteTrade: true } &&
               IsPendingFor(latest, account.AccountantAccountId) &&
               latest.TradeDirection == payment.TradeDirection &&
               latest.TradeAmountGil == payment.TradeAmountGil &&
               latest.TradeTargetCharacterName == payment.TradeTargetCharacterName &&
               latest.TradeTargetWorldName == payment.TradeTargetWorldName &&
               before?.StandingBalanceGil == account.StandingBalanceGil &&
               !IsStaleFinalization(latest, account);
    }
}
