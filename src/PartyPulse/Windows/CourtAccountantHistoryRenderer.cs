using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PartyPulse.Court;
using PartyPulse.Models;
using PartyPulse.Services;

namespace PartyPulse.Windows;

internal sealed class CourtAccountantHistoryRenderer
{
    private const int PageSize = 10;
    private Guid profileId;
    private long accountId;
    private int page;
    private CourtManagementViewResponse? lastView;
    private CourtAccountantHistory? history;

    public void Draw(VenueConnectionConfiguration venue, CourtManagementViewResponse view, CourtAccountantSummary account)
    {
        if (profileId != venue.ProfileId || accountId != account.AccountantAccountId)
        {
            profileId = venue.ProfileId;
            accountId = account.AccountantAccountId;
            page = 0;
            history = null;
            lastView = null;
        }

        ImGui.Spacing();
        if (!ImGui.CollapsingHeader("Balance history"))
            return;

        if (history is null || !ReferenceEquals(lastView, view))
        {
            history = CourtAccountantHistory.Build(account, view.Transactions);
            lastView = view;
        }

        if (!history.IsReconciled)
        {
            ImGui.TextWrapped("Confirmed changes don't add up to the current balance. Refresh Court Services to check the history.");
            return;
        }

        var count = history.Rows.Count;
        if (count == 0)
        {
            ImGui.TextDisabled("No confirmed balance changes yet.");
            return;
        }

        if (history.PeakAt is { } peakAt)
        {
            ImGui.TextColored(PartyPulseUi.Info, $"Most needed up front for staff payouts    {history.PeakFundsNeededGil:N0} gil");
            ImGui.TextWrapped(
                $"Staff payouts were furthest ahead of collections on {VenueTimeZone.Format(venue, peakAt, "d MMM yyyy")}. " +
                "Each club transfer starts a new period.");
        }

        if (count > PageSize)
        {
            page = Math.Min(page, (count - 1) / PageSize);
            ImGui.BeginDisabled(page == 0);
            if (ImGui.SmallButton("Newer##AccountantHistory"))
                page--;
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled((page + 1) * PageSize >= count);
            if (ImGui.SmallButton("Older##AccountantHistory"))
                page++;
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.TextDisabled($"{page * PageSize + 1}-{Math.Min((page + 1) * PageSize, count)} of {count} changes");
        }
        else
        {
            page = 0;
        }

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable;
        if (!ImGui.BeginTable("CourtAccountantHistory", 4, flags))
            return;

        ImGui.TableSetupColumn("Confirmed", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("30 Sept 26  23:59").X);
        ImGui.TableSetupColumn("Activity", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Change (gil)", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("+999,999,999").X);
        ImGui.TableSetupColumn("Balance after (gil)", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Club owed 999,999,999").X);
        ImGui.TableHeadersRow();

        var end = Math.Min(count, (page + 1) * PageSize);
        for (var i = page * PageSize; i < end; i++)
        {
            var row = history.Rows[i];
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(VenueTimeZone.Format(venue, row.Timestamp, "dd MMM yy  HH:mm"));
            ImGui.TableNextColumn();
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(row.Activity);
            ImGui.PopTextWrapPos();
            if (ImGui.IsItemHovered())
            {
                var transaction = row.Transaction;
                ImGui.SetTooltip($"Transaction #{transaction.TransactionId}   |   Trade {transaction.TradeAmountGil:N0} gil" +
                    (transaction.TransactionType == "accountant_prepay" && transaction.SalaryGil > 0
                        ? $"\nThe accountant's salary of {transaction.SalaryGil:N0} gil was included in the trade and did not change the balance."
                        : string.Empty));
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{row.Transaction.LedgerDeltaGil:+#,0;-#,0;0}");
            ImGui.TableNextColumn();
            DrawBalanceBar(row.BalanceAfterGil, history.LargestBalanceMagnitudeGil);
        }
        ImGui.EndTable();
    }

    private static void DrawBalanceBar(decimal balance, decimal scale)
    {
        if (balance == 0)
        {
            ImGui.TextDisabled("Settled");
            return;
        }

        // Keep the same scale when paging so deposits and shortfalls remain comparable.
        var color = balance < 0 ? PartyPulseUi.Warning : PartyPulseUi.Success;
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X * (float)(Math.Abs(balance) / scale);
        var end = start + new Vector2(width, ImGui.GetTextLineHeight());
        ImGui.GetWindowDrawList().AddRectFilled(start, end, ImGui.GetColorU32(color with { W = 0.22f }));
        ImGui.TextColored(color, balance < 0 ? $"Club owed {-balance:N0}" : $"Held {balance:N0}");
    }
}
