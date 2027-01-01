using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using PartyPulse.Contracts.OpeningGifts;
using PartyPulse.Gifts;
using PartyPulse.Models;
using PartyPulse.Services;

namespace PartyPulse.Windows;

internal sealed class GiftTrackerRenderer(Plugin plugin)
{
    private readonly GiftTracker tracker = plugin.Gifts;
    private readonly List<GiftItem> items = [];
    private (Guid Profile, long Opening, PlayerIdentity Sender) draft;
    private int gil;
    private string itemFilter = string.Empty;
    private string playerFilter = string.Empty;
    private bool onlyWaiting;
    private bool onlyNearby;
    private bool editing;
    private string tell = string.Empty;
    private bool releaseAbandoned;
    private long releaseVersion;
    private GiftInventory inventory = new(0, []);
    private string? inventoryError;
    private long nextInventoryRead;
    private static float Scale => ImGuiHelpers.GlobalScale;

    public void Draw(VenueConnectionConfiguration venue, MainSubtab subtab)
    {
        var giving = subtab == MainSubtab.GiftsGive;
        if (!plugin.IdentityProvider.TryGetCurrent(out var sender, out var reason) || sender is null)
        {
            ImGui.TextWrapped(reason);
            return;
        }
        tracker.Open(venue, sender);
        var database = tracker.Database;
        if (!GiftNavigation.CanOpen(subtab, database.CanCreate, database.CanGive))
            return;
        if (giving)
            tracker.TrackArrivals();
        var locked = tracker.SelectionLocked;
        ImGui.BeginDisabled(database.Busy || (locked && database.Error is null));
        if (ImGui.SmallButton("Refresh"))
        {
            database.Refresh();
            nextInventoryRead = 0;
            editing = false;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextDisabled(database.Busy ? "Syncing gifts…" : giving ? "Give gifts" : "Create gifts");
        if (database.Error is { } error)
        {
            ImGui.TextWrapped(error);
            ImGui.TextWrapped("Refresh to reload the saved gift and check any outstanding trade.");
            return;
        }
        if (!database.Ready)
            return;

        static GiftOpening ToOpening(GiftOpeningDto row) => new(row.OpeningId, row.Title, row.OpensAt, row.ClosesAt);
        var now = DateTimeOffset.UtcNow;
        var rows = database.Openings.Where(row => !giving || row.Version > 0).ToArray();
        var current = database.CurrentOpening;
        var live = current is not null && GiftTracker.IsActive(current) &&
                   rows.Any(o => o.OpeningId == current.OpeningId && !o.IsCancelled)
            ? new GiftOpening(current.OpeningId, current.Title, current.OpensAt, current.ClosesAt) : null;
        var choices = GiftOpeningChoice.Build(now, live,
            rows.Where(o => !o.IsCancelled).Select(ToOpening),
            rows.Where(o => o.Version > 0).Select(o => (o.OpeningId, (GiftOpening?)ToOpening(o))));
        if (choices.Count == 0)
        {
            ImGui.TextWrapped(giving ? "No prepared gifts yet. Refresh after a package has been created." :
                "Schedule a venue opening to prepare your first gift.");
            return;
        }

        string Label(GiftOpeningChoice choice)
        {
            var value = choice.Opening!;
            var state = choice.Mode switch
            {
                GiftOpeningMode.Live => "Live",
                GiftOpeningMode.Upcoming => choice.HasSession ? "Prepared" : "Upcoming",
                _ when rows.Any(o => o.OpeningId == choice.Id && o.IsCancelled) => "Cancelled",
                _ when value.ClosesAt > now => "Waiting for opening",
                _ => "Past"
            };
            return $"{state}  ·  {VenueTimeZone.Format(venue, value.OpensAt, "ddd d MMM yyyy HH:mm")}  ·  {value.Title ?? "Opening"}  #{choice.Id}";
        }

        var selected = choices.FirstOrDefault(choice => choice.Id == tracker.SelectedId) ?? choices[0];
        ImGui.TextUnformatted("Opening");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.BeginDisabled(database.Busy || locked);
        if (ImGui.BeginCombo("##Opening", Label(selected), ImGuiComboFlags.HeightLarge))
        {
            foreach (var choice in choices)
            {
                if (ImGui.Selectable($"{Label(choice)}###gift-opening-{choice.Id}", choice.Id == selected.Id))
                    selected = choice;
                if (choice.Id == selected.Id)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
        tracker.Select(selected.Id);
        if (selected.Id != tracker.SelectedId || (selected.HasSession && tracker.Session is null))
            return;
        if (draft != (venue.ProfileId, selected.Id, sender))
        {
            draft = (venue.ProfileId, selected.Id, sender);
            tell = string.Empty;
            releaseAbandoned = false;
            items.Clear();
            gil = 0;
            playerFilter = itemFilter = string.Empty;
            onlyWaiting = onlyNearby = editing = false;
            nextInventoryRead = 0;
        }

        if (giving && tracker.Reserving)
        {
            ImGui.TextWrapped("Reserving this gift before starting Dropbox…");
            DrawCancel();
            return;
        }
        ImGui.BeginDisabled(database.Busy);
        try
        {
            if (tracker.Message is { } message)
                ImGui.TextWrapped(message);
            if (selected.Mode == GiftOpeningMode.History)
            {
                editing = false;
                if (tracker.Session is { } past)
                    DrawHistory(venue, past, giving && !rows.Any(o => o.OpeningId == selected.Id && o.IsCancelled));
                return;
            }
            DrawGift(venue, sender, selected.Opening!, selected.Mode == GiftOpeningMode.Live ? current : null, giving);
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }

    private void DrawGift(VenueConnectionConfiguration venue, PlayerIdentity sender, GiftOpening opening, GreeterOpeningSummary? live, bool giving)
    {
        ImGui.TextDisabled(live is null
            ? $"Opens {VenueTimeZone.Format(venue, opening.OpensAt, "g")}. Trading starts when the opening goes live."
            : $"Closes {VenueTimeZone.Format(venue, opening.ClosesAt, "t")}");
        if (Environment.TickCount64 >= nextInventoryRead)
        {
            inventoryError = GiftInventory.TryRead(out inventory, out var error) ? null : error;
            nextInventoryRead = Environment.TickCount64 + 2000;
        }
        if (tracker.Session?.CanEdit == false)
            editing = false;
        if (!giving && (tracker.Session is null || editing))
        {
            DrawSetup(sender, opening);
            return;
        }

        if (tracker.Session is not { } session)
            return;
        if (!giving && tracker.Preparing is null && session.CanEdit)
        {
            if (ImGui.SmallButton("Edit gift"))
            {
                items.Clear();
                items.AddRange(session.Bundle.Items);
                gil = session.Bundle.Gil;
                editing = true;
                return;
            }
            ImGui.SameLine();
        }
        ImGui.TextWrapped($"Per player   {session.Bundle}");
        if (!giving)
        {
            ImGui.TextWrapped(session.CanEdit ? "Saved. Anyone with Give access can hand out this package from their own inventory." :
                "This package is locked because a trade is pending or a gift has been delivered.");
            return;
        }
        DrawTell();
        var atVenue = live is not null && tracker.AtVenue(live);
        if (live is not null && !atVenue)
            ImGui.TextWrapped($"Local tracking and trades are paused. Go to {live.AddressDisplay}.");
        var stockIssue = inventoryError ?? session.Bundle.CheckStock(inventory.Gil, inventory.Count);
        if (tracker.Preparing is { } preparing)
        {
            ImGui.TextColored(PartyPulseUi.Warning, $"Preparing Dropbox for {preparing.DisplayName}… Keep them targeted.");
            DrawCancel();
        }
        else if (session.Pending is { } pendingPlayer)
            DrawConfirmation(session, pendingPlayer);
        else if (stockIssue is not null)
            ImGui.TextColored(PartyPulseUi.Warning, stockIssue);
        else
            DrawSupply(session.Bundle);

        if (live is not null)
            DrawRoster(session, atVenue, stockIssue);
    }

    private void DrawHistory(VenueConnectionConfiguration venue, GiftSession session, bool canResolve)
    {
        var roster = session.Recipients.Values;
        var received = roster.Count(player => player.Status == GiftStatus.Received);
        var totals = session.Bundle.Items.Select(item => $"{(long)received * item.Quantity:N0} × {item.Label}");
        if (session.Bundle.Gil > 0)
            totals = totals.Append($"{(long)received * session.Bundle.Gil:N0} gil");
        ImGui.TextWrapped($"Per player   {session.Bundle}");
        ImGui.TextWrapped($"Confirmed total   {string.Join("  +  ", totals)}");
        ImGui.TextDisabled($"{received} received     {roster.Count(p => p.Status == GiftStatus.Waiting)} waiting     " +
                           $"{roster.Count(p => p.Status == GiftStatus.Excluded)} excluded");
        if (canResolve && session.Pending is { } pending)
        {
            if (session.PendingIsMine)
                DrawTell();
            DrawConfirmation(session, pending);
        }
        ImGui.SetNextItemWidth(225 * Scale);
        ImGui.InputTextWithHint("##HistorySearch", "Find player or world", ref playerFilter, 100);
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable;
        if (!ImGui.BeginTable("GiftHistory", 3, flags, new Vector2(0, Math.Max(150 * Scale, ImGui.GetContentRegionAvail().Y))))
            return;
        ImGui.TableSetupColumn("Player");
        ImGui.TableSetupColumn("Gift");
        ImGui.TableSetupColumn("Confirmed");
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();
        foreach (var player in roster.Where(p => p.DisplayName.Contains(playerFilter, StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(p => p.ReceivedAt).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextWrapped(player.DisplayName);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(player.Status == GiftStatus.AwaitingConfirmation ? "Unconfirmed" : player.Status.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(player.ReceivedAt is { } time ? VenueTimeZone.Format(venue, time, "g") : "—");
        }
        ImGui.EndTable();
    }

    private void DrawSetup(PlayerIdentity sender, GiftOpening opening)
    {
        PartyPulseUi.SectionHeader("Gift per player",
            "Choose items, gil, or both. Everyone gets the same bundle once. You can edit it until the first confirmed delivery.");
        if (editing && ImGui.SmallButton("Cancel changes"))
        {
            editing = false;
            return;
        }
        if (inventoryError is not null)
        {
            ImGui.TextWrapped(inventoryError);
            return;
        }

        ImGui.SetNextItemWidth(175 * Scale);
        if (ImGui.InputInt("Gil", ref gil, 1000, 10000))
            gil = Math.Max(0, gil);
        ImGui.SameLine();
        ImGui.TextDisabled($"{inventory.Gil:N0} available");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##GiftInventory", "Add a tradable item from your bags or crystals", ImGuiComboFlags.HeightLarge))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##ItemSearch", "Search by name or item ID", ref itemFilter, 100);
            var found = false;
            foreach (var entry in inventory.Items)
            {
                if (items.Any(item => item.ItemId == entry.ItemId && item.Hq == entry.Hq))
                    continue;
                var candidate = new GiftItem(entry.ItemId, entry.Hq, entry.Name, 1);
                if (!candidate.Label.Contains(itemFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                found = true;
                if (ImGui.Selectable($"{candidate.Label}   ·   {entry.Quantity:N0} available"))
                {
                    items.Add(candidate);
                    itemFilter = string.Empty;
                    break;
                }
            }
            if (!found)
                ImGui.TextDisabled("No matching items to add.");
            ImGui.EndCombo();
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            ImGui.PushID($"{item.ItemId}-{item.Hq}");
            ImGui.SetNextItemWidth(120 * Scale);
            var quantity = item.Quantity;
            if (ImGui.InputInt("##Quantity", ref quantity, 1, 10))
                items[i] = item with { Quantity = Math.Max(1, quantity) };
            ImGui.SameLine();
            var remove = ImGui.SmallButton("Remove");
            ImGui.SameLine();
            ImGui.TextWrapped($"{item.Label}   ·   {inventory.Count(item.ItemId, item.Hq):N0} available");
            ImGui.PopID();
            if (remove)
                items.RemoveAt(i--);
        }

        var bundle = new GiftBundle(gil, items.ToArray());
        var error = bundle.CheckStock(inventory.Gil, inventory.Count);
        ImGui.Spacing();
        if (error is not null)
        {
            ImGui.TextWrapped(error);
            if (bundle.Validate() is null)
                ImGui.TextDisabled("You can save now and restock before trading.");
        }
        else
        {
            ImGui.TextWrapped($"Per player   {bundle}");
            DrawSupply(bundle);
        }
        ImGui.BeginDisabled(bundle.Validate() is not null);
        if (ImGui.Button(editing ? "Save gift" : "Create gift session"))
        {
            if (editing)
                tracker.Edit(bundle, opening);
            else
                tracker.Create(sender, bundle, opening);
            editing = false;
        }
        ImGui.EndDisabled();
    }

    private void DrawSupply(GiftBundle bundle)
    {
        var capacity = bundle.Gil > 0 ? (int)(inventory.Gil / bundle.Gil) : int.MaxValue;
        var slots = 0;
        foreach (var item in bundle.Items)
        {
            var stock = inventory.Items.First(entry => entry.ItemId == item.ItemId && entry.Hq == item.Hq);
            capacity = Math.Min(capacity, stock.Quantity / item.Quantity);
            slots += stock.SlotsFor(item.Quantity);
        }
        ImGui.TextDisabled($"Stock for {capacity:N0} complete gifts");
        if (slots > 5 || bundle.Gil > 1_000_000)
            ImGui.TextWrapped("Dropbox will split this gift across trades. Verify every part before confirming.");
    }

    private void DrawTell()
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##GiftTell", "Optional tell to the recipient after confirmation", ref tell, 180);
        if (!string.IsNullOrWhiteSpace(tell))
            ImGui.TextDisabled("Sent once to each confirmed recipient for this opening. Clear to turn off.");
    }

    private void DrawCancel()
    {
        ImGui.BeginDisabled(tracker.TradeOpen);
        if (ImGui.Button("Cancel gift"))
            tracker.CancelTrade();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(tracker.TradeOpen ? "Close the trade window first." :
                "Stops the gift queue and returns the player to waiting. Only cancel if nothing was delivered.");
    }

    private void DrawConfirmation(GiftSession session, GiftRecipient player)
    {
        if (!session.PendingIsMine)
        {
            ImGui.TextWrapped($"Another giver is trading with {player.DisplayName}.");
            if (session.CanCancelPending)
            {
                if (releaseVersion != session.Version)
                {
                    releaseAbandoned = false;
                    releaseVersion = session.Version;
                }
                ImGui.Checkbox("I verified that the other giver stopped trading and nothing was sent", ref releaseAbandoned);
                ImGui.BeginDisabled(!releaseAbandoned || tracker.TradeOpen);
                if (ImGui.Button("Release abandoned gift"))
                {
                    tracker.CancelTrade();
                    releaseAbandoned = false;
                }
                ImGui.EndDisabled();
            }
            return;
        }

        ImGui.TextColored(PartyPulseUi.Warning, $"Check delivery to {player.DisplayName}");
        var validTell = GiftTell.TryBuild(player, tell, out _);
        ImGui.TextWrapped(!validTell ? "Shorten or clear the tell before confirming." :
            tracker.TradeOpen ? "Finish the trade and close the window first." :
            !tracker.SawTrade ? "No trade window detected for this player. Cancel if nothing was sent." :
            "Verify every part was delivered. For a partial gift, send only the remainder before confirming.");
        ImGui.BeginDisabled(!tracker.CanConfirm || !validTell);
        if (ImGui.Button("Confirm received"))
        {
            tracker.ConfirmTrade(tell);
            nextInventoryRead = 0;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        DrawCancel();
    }

    private void DrawRoster(GiftSession session, bool atVenue, string? stockIssue)
    {
        var recipients = session.Recipients.Values;
        var waiting = recipients.Count(player => player.Status == GiftStatus.Waiting);
        var received = recipients.Count(player => player.Status == GiftStatus.Received);
        var excluded = recipients.Count(player => player.Status == GiftStatus.Excluded);
        var busy = tracker.Preparing is not null || session.Pending is not null;
        ImGui.Separator();
        ImGui.TextUnformatted($"{recipients.Count} guests     {waiting} waiting     {received} received     {excluded} excluded" +
                              (session.Pending is not null ? "     1 to verify" : string.Empty));
        ImGui.SetNextItemWidth(200 * Scale);
        ImGui.InputTextWithHint("##GiftGuestSearch", "Find player or world", ref playerFilter, 100);
        ImGui.SameLine();
        ImGui.Checkbox("Waiting only", ref onlyWaiting);
        ImGui.SameLine();
        ImGui.Checkbox("Nearby only", ref onlyNearby);

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable |
                    ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("OpeningGifts", 3, flags,
                new Vector2(0, Math.Max(160 * Scale, ImGui.GetContentRegionAvail().Y))))
            return;
        ImGui.TableSetupColumn("Player");
        ImGui.TableSetupColumn("Gift", ImGuiTableColumnFlags.WidthFixed, 90 * Scale);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 245 * Scale);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();

        var rows = recipients
            .Where(player => (!onlyWaiting || player.Status == GiftStatus.Waiting) &&
                             player.DisplayName.Contains(playerFilter, StringComparison.OrdinalIgnoreCase))
            .Select(player => (Player: player, Seen: atVenue ? tracker.Nearby(player) : null))
            .Where(row => !onlyNearby || (row.Seen is not null && GiftTracker.IsNearby(row.Seen.DistanceSquared)))
            .OrderBy(row => row.Player.Status)
            .ThenBy(row => row.Seen is null ? 2 : GiftTracker.IsNearby(row.Seen.DistanceSquared) ? 0 : 1)
            .ThenBy(row => row.Player.CharacterName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Player.WorldName, StringComparer.OrdinalIgnoreCase);
        var any = false;
        var target = Plugin.TargetManager.Target?.GameObjectId;
        foreach (var (player, seen) in rows)
        {
            any = true;
            ImGui.PushID(player.DisplayName);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextWrapped(player.DisplayName);
            var close = seen is not null && GiftTracker.IsNearby(seen.DistanceSquared);
            if (seen is not null)
                ImGui.TextColored(close ? PartyPulseUi.Success : PartyPulseUi.Muted,
                    $"{(close ? "Nearby" : "Visible")}  ·  {MathF.Sqrt(seen.DistanceSquared):0.0}y");
            else
                ImGui.TextDisabled(atVenue ? "Not visible" : "Tracking paused");
            ImGui.TableNextColumn();
            var (label, color) = player.Status switch
            {
                GiftStatus.Received => ("Received", PartyPulseUi.Success),
                GiftStatus.Excluded => ("Excluded", PartyPulseUi.Muted),
                GiftStatus.AwaitingConfirmation => ("Verify", PartyPulseUi.Warning),
                _ => ("Waiting", PartyPulseUi.Info),
            };
            ImGui.TextColored(color, label);
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(busy);
            ImGui.BeginDisabled(seen is null);
            if (ImGui.SmallButton("Target"))
                tracker.Target(player);
            ImGui.EndDisabled();
            if (player.Status == GiftStatus.Waiting)
            {
                ImGui.SameLine();
                var targeted = seen is not null && target == seen.GameObjectId;
                ImGui.BeginDisabled(session.IsSender(player) || !targeted || !close || stockIssue is not null);
                if (ImGui.SmallButton("Trade (Dropbox)"))
                    tracker.PrepareTrade(player);
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(stockIssue ?? (!close ? $"Move within {GiftTracker.NearbyYalms}y to trade." :
                        targeted ? $"Send the full gift to {player.DisplayName}." : "Target this player first."));
                ImGui.SameLine();
                if (ImGui.SmallButton("Exclude"))
                    tracker.ChangeStatus(player, GiftStatus.Excluded);
            }
            else if (player.Status == GiftStatus.Excluded)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Include"))
                    tracker.ChangeStatus(player, GiftStatus.Waiting);
            }
            ImGui.EndDisabled();
            ImGui.PopID();
        }
        if (!any)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextWrapped(recipients.Count == 0 ? "Waiting for arrivals…" : "No matching players.");
        }
        ImGui.EndTable();
    }
}
