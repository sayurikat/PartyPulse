using PartyPulse.Contracts.Court;
using PartyPulse.Court;
using static PartyPulse.Court.CourtAccountantPayments;

namespace PartyPulse.NavigationTests;

internal static partial class Program
{
    private static CourtAccountantSummary Accountant(long standing, long salary = 0) =>
        new(7, 42, "Accountant", 11, "Accountant", standing, salary, true);

    private static readonly CourtTransactionSummary PendingFinalization = new(
        1, "accountant_finalize", "accountant", null, null, null, AccountantAccountId: 7,
        3, "Finance", 3, "Accountant", "Shiva", "Finance", "Shiva",
        0, 0, 0, 0, 0, 0, StandingBalanceBeforeGil: -100, LedgerDeltaGil: 100,
        "finance_to_accountant", 100, "pending", default, 3, "Finance", null, null, null,
        true, true, true, false, "Accountant", "Shiva", []);

    private static void AccountantPrepayCoversOutstandingAndAddsSalaryOnce()
    {
        Check(-17_000_000, 0, 10_000_000, 17_000_000, 27_000_000, 27_000_000, 10_000_000);
        Check(-17_000_000, 500_000, 10_000_000, 17_000_000, 27_000_000, 27_500_000, 10_000_000);
        Check(-500, 0, 0, 500, 500, 500, 0);
        Check(0, 300, 0, 0, 0, 300, 0);
        Check(0, 0, 0, 0, 0, 0, 0);
        Check(500, 0, 700, 0, 200, 200, 700);
        Check(500, 0, 500, 0, 0, 0, 500);
        Check(500, 300, 200, 0, 0, 300, 500);
        Check(long.MaxValue, 0, 1, 0, 0, 0, long.MaxValue);

        static void Check(long standing, long salary, int target, long reimbursement, long prepay, long trade, long after)
        {
            var test = $"Accountant prepay with {standing} standing, {salary} salary and {target} target";
            True(TryPreview(Accountant(standing, salary), target, out var preview), test);
            Equal(reimbursement, preview.ReimbursementGil, test);
            Equal(prepay - reimbursement, preview.TopUpGil, test);
            Equal(prepay, preview.PrepayGil, test);
            Equal(trade, preview.TradeAmountGil, test);
            Equal(after, preview.BalanceAfterGil, test);
        }
    }

    private static void AccountantPrepayRejectsInvalidAmounts()
    {
        const string test = nameof(AccountantPrepayRejectsInvalidAmounts);
        False(TryPreview(Accountant(-100), -1, out _), test);
        False(TryPreview(Accountant(long.MinValue), 0, out _), test);
        False(TryPreview(Accountant(-long.MaxValue), 1, out _), test);
        False(TryPreview(Accountant(-1, long.MaxValue), 0, out _), test);
    }

    private static CourtTransactionSummary ConfirmedChange(int id, long delta, string type = "staff_settlement") =>
        PendingFinalization with
        {
            TransactionId = id, TransactionType = type, Status = "confirmed",
            CreatedAt = DateTimeOffset.UnixEpoch.AddMinutes(id),
            ConfirmedAt = DateTimeOffset.UnixEpoch.AddMinutes(id),
            LedgerDeltaGil = delta, TradeAmountGil = Math.Abs(delta),
        };

    private static void AccountantHistoryOrdersConfirmedBalanceChanges()
    {
        const string test = nameof(AccountantHistoryOrdersConfirmedBalanceChanges);
        CourtTransactionSummary[] transactions =
        [
            ConfirmedChange(2, -10) with { ConfirmedAt = DateTimeOffset.UnixEpoch.AddMinutes(3) },
            ConfirmedChange(1, -75) with { ConfirmedAt = DateTimeOffset.UnixEpoch.AddMinutes(5) },
            ConfirmedChange(3, 40) with { ConfirmedAt = null },
            ConfirmedChange(4, 0),
            ConfirmedChange(5, 100) with { AccountantAccountId = 8 },
            ConfirmedChange(6, 100) with { Status = "cancelled" },
            ConfirmedChange(7, 100) with { Status = "pending" },
        ];
        var history = CourtAccountantHistory.Build(Accountant(-45), transactions);
        True(history.IsReconciled, test);
        True(history.Rows.Select(row => row.Transaction.TransactionId).SequenceEqual([1L, 3L, 2L]), test);
        True(history.Rows.Select(row => row.BalanceAfterGil).SequenceEqual([-45m, 30m, -10m]), test);
        False(CourtAccountantHistory.Build(Accountant(-44), transactions).IsReconciled, test);
    }

    private static void AccountantPeakTracksStaffShortfallsBetweenClubPayments()
    {
        const string test = nameof(AccountantPeakTracksStaffShortfallsBetweenClubPayments);
        var history = CourtAccountantHistory.Build(Accountant(-95),
        [
            ConfirmedChange(1, -70),
            ConfirmedChange(2, 200, "accountant_prepay"),
            ConfirmedChange(3, 40),
            ConfirmedChange(4, -90),
            ConfirmedChange(5, 0, "accountant_prepay") with { SalaryGil = 500, TradeAmountGil = 500 },
            ConfirmedChange(6, -70),
            ConfirmedChange(7, 90),
            ConfirmedChange(8, -100, "accountant_finalize"),
            ConfirmedChange(9, -95),
        ]);
        True(history.IsReconciled, test);
        Equal(8, history.Rows.Count, test);
        Equal(120m, history.PeakFundsNeededGil, test);
    }

    private static void AccountantDepositHistorySeparatesSalaryAndShortfall()
    {
        const string test = nameof(AccountantDepositHistorySeparatesSalaryAndShortfall);
        var history = CourtAccountantHistory.Build(Accountant(10_000_000),
        [
            ConfirmedChange(1, 10_000_000, "accountant_prepay"),
            ConfirmedChange(2, -27_000_000) with { StaffDisplayName = "Sam" },
            ConfirmedChange(3, 27_000_000, "accountant_prepay") with { TradeAmountGil = 27_500_000, SalaryGil = 500_000 },
        ]);
        True(history.IsReconciled, test);
        Equal(27_000_000m, history.PeakFundsNeededGil, test);
        Equal(17_000_000m, history.LargestBalanceMagnitudeGil, test);
        Equal("Paid Sam", history.Rows[1].Activity, test);
        Equal(-17_000_000m, history.Rows[1].BalanceAfterGil, test);
        Equal("Reimbursement + top-up", history.Rows[0].Activity, test);
        Equal(10_000_000m, history.Rows[0].BalanceAfterGil, test);
    }

    private static void PendingAccountantPaymentsAreAccountSpecific()
    {
        const string test = nameof(PendingAccountantPaymentsAreAccountSpecific);
        var pending = PendingFinalization;
        True(IsPendingFor(pending, 7), test);
        True(IsPendingFor(pending with { TransactionType = "accountant_prepay" }, 7), test);
        False(IsPendingFor(pending, 8), test);
        False(IsPendingFor(pending with { TransactionType = "staff_settlement" }, 7), test);
        False(IsPendingFor(pending with { Status = "confirmed" }, 7), test);
        False(IsPendingFor(pending with { Status = "cancelled" }, 7), test);
    }

    private static void OnlyPendingFinalizationsCanBecomeStale()
    {
        const string test = nameof(OnlyPendingFinalizationsCanBecomeStale);
        var pending = PendingFinalization;
        var changed = Accountant(100);
        True(IsStaleFinalization(pending, changed), test);
        False(IsStaleFinalization(pending, Accountant(-100, 500)), test);
        False(IsStaleFinalization(pending, null), test);
        False(IsStaleFinalization(pending with { Status = "confirmed" }, changed), test);
        False(IsStaleFinalization(pending with { TransactionType = "accountant_prepay" }, changed), test);
    }

    private static CourtManagementViewResponse CourtView(CourtAccountantSummary account, params CourtTransactionSummary[] transactions) =>
        new(new(false, true, false, true, false), default, 0, null, 0, 0, 0, [], [], [account], [], transactions, [], []);

    private static void AccountantPaymentCreationChecksTheLatestAccount()
    {
        const string test = nameof(AccountantPaymentCreationChecksTheLatestAccount);
        var account = Accountant(-100);
        var pending = PendingFinalization with { TransactionType = "accountant_prepay" };
        var other = pending with { AccountantAccountId = 8 };
        var unrelated = CourtView(account, other, pending with { TransactionType = "staff_settlement" });
        True(CanCreate(unrelated, account), test);
        True(FirstPendingAccount(unrelated) is null, test);
        var blocked = CourtView(account, other, pending);
        Equal(account, FirstPendingAccount(blocked), test);
        False(CanCreate(blocked, account), test);
        False(CanCreate(CourtView(Accountant(0)), account), test);
        False(CanCreate(CourtView(Accountant(-100, 200)), account), test);
    }

    private static void AccountantDropboxRequiresAnUnchangedPendingPayment()
    {
        const string test = nameof(AccountantDropboxRequiresAnUnchangedPendingPayment);
        var account = Accountant(-100);
        var payment = PendingFinalization;
        var view = CourtView(account, payment);
        True(CanStartTrade(payment, view, view), test);
        False(CanStartTrade(payment, view, CourtView(Accountant(-50), payment)), test);
        False(CanStartTrade(payment, view, CourtView(account)), test);
        var missing = view with { AccountantAccounts = [] };
        False(CanStartTrade(payment, missing, missing), test);
        foreach (var changed in new[]
        {
            payment with { Status = "cancelled" },
            payment with { Status = "confirmed" },
            payment with { CanExecuteTrade = false },
            payment with { TradeAmountGil = 200 },
            payment with { TradeTargetWorldName = "Odin" },
            payment with { TradeTargetCharacterName = "Other" }
        })
            False(CanStartTrade(payment, view, CourtView(account, changed)), test);
    }

    private static void AccountantBalancesExplainWhoHoldsTheGil()
    {
        const string test = nameof(AccountantBalancesExplainWhoHoldsTheGil);
        Equal("Club owes the accountant 100 gil", DescribeBalance(-100), test);
        Equal("Accountant holds 100 gil for the club", DescribeBalance(100), test);
        Equal("Court balance settled", DescribeBalance(0), test);
        Equal("Club pays the accountant 100 gil", DescribeTrade("finance_to_accountant", 100), test);
        Equal("Accountant returns 100 gil to the club", DescribeTrade("accountant_to_finance", 100), test);
    }
}
