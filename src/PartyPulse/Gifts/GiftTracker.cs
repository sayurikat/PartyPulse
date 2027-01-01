using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using PartyPulse.Api;
using PartyPulse.Authentication;
using PartyPulse.Greeter;
using PartyPulse.Integrations.Dropbox;
using PartyPulse.Models;

namespace PartyPulse.Gifts;

internal sealed class GiftTracker(Plugin plugin, DropboxApi dropbox, PartyPulseApiClient apiClient)
{
    // Keep the automatic queue conservative. Dropbox will otherwise keep trying
    // to trade with a visible player even when they are across the room.
    public const int NearbyYalms = 3;
    public static bool IsNearby(float distanceSquared) => distanceSquared <= NearbyYalms * NearbyYalms;

    private readonly GreeterNearbyTracker nearby = new(Plugin.ObjectTable);
    private long nextScan;
    private sealed record Preparation(GiftRecipient Player, ulong ObjectId, long StartAt);
    private Preparation? preparing;
    private bool tracking;
    private bool reserving;
    private bool cancelRequested;
    private sealed record Attempt(long Opening, long Version, string Recipient, uint EntityId);
    private Attempt? attempt;
    private bool sawTrade;
    private bool queueActive;

    public bool Reserving => reserving;
    public bool SelectionLocked => preparing is not null || reserving ||
        (Session is { PendingIsMine: true, Pending: not null } &&
         Database.Openings.Any(row => row.OpeningId == SelectedId && !row.IsCancelled));
    public bool TradeOpen => Plugin.Condition[ConditionFlag.TradeOpen];
    public bool SawTrade => sawTrade && Session is { PendingIsMine: true, Pending: { } player } session &&
        attempt is { } current && current.Opening == session.OpeningId && current.Version == session.Version &&
        current.Recipient == player.DisplayName;
    public bool CanConfirm => CanChange && Database.CanGive && SawTrade && !TradeOpen && !queueActive &&
        dropbox.EnsureNotBusy().Success;
    public void TrackArrivals() => tracking = Database.CanGive;

    public GiftDatabase Database { get; } = new(plugin, apiClient);
    public long SelectedId { get; private set; }
    public GiftSession? Session => Database.Get(SelectedId);
    public string? Message { get; private set; }
    public GiftRecipient? Preparing => preparing?.Player;
    private bool CanChange => Database.Ready && !Database.Busy && Database.Error is null && preparing is null;

    public void Open(VenueConnectionConfiguration venue, PlayerIdentity sender)
    {
        if (Database.Matches(venue.ProfileId, sender))
        {
            if (!Database.Ready)
                Database.Refresh(false);
            return;
        }
        tracking = reserving = cancelRequested = sawTrade = queueActive = false;
        attempt = null;
        SelectedId = 0;
        preparing = null;
        Message = null;
        nearby.Clear();
        Database.Bind(venue, sender);
    }

    public void Select(long id)
    {
        if (SelectedId != id)
        {
            if (!CanChange || SelectionLocked)
                return;
            SelectedId = id;
            Message = null;
        }
        Database.EnsureLoaded(id);
    }

    private bool CanConfigure(GiftOpening opening) =>
        Database.CanCreate && CanChange && opening.OpeningId == SelectedId && opening.ClosesAt > DateTimeOffset.UtcNow &&
        Database.Openings.Any(o => o.OpeningId == SelectedId && !o.IsCancelled && o.Version == (Session?.Version ?? 0));

    public void Create(PlayerIdentity sender, GiftBundle bundle, GiftOpening opening)
    {
        if (Session is not null || bundle.Validate() is not null || !CanConfigure(opening) ||
            plugin.Configuration.GetSelectedVenue() is not { } venue || !Database.Matches(venue.ProfileId, sender))
            return;
        Database.Save(new GiftSession(venue.ProfileId, SelectedId, sender, bundle));
        nextScan = 0;
    }

    public void Edit(GiftBundle bundle, GiftOpening opening)
    {
        if (CanConfigure(opening) && Session is { } session && session.TryEdit(bundle))
        {
            Message = null;
            Database.Save(session);
        }
    }

    public static bool IsActive(GreeterOpeningSummary opening)
    {
        var now = DateTimeOffset.UtcNow;
        return opening.OpeningId > 0 && opening.OpensAt <= now && now < opening.ClosesAt;
    }

    public bool AtVenue(GreeterOpeningSummary opening) =>
        !Plugin.Condition[ConditionFlag.BetweenAreas] && !Plugin.Condition[ConditionFlag.BetweenAreas51] &&
        Plugin.ObjectTable.LocalPlayer is not null &&
        plugin.LocationProvider.IsAtOpeningLocation(
            opening.AddressWorldName, opening.AddressCityName, opening.AddressWard, opening.AddressPlot,
            opening.LocationType, opening.OutdoorLocationName, out _);

    private bool IsCurrent(VenueConnectionConfiguration venue, GiftSession session) =>
        venue.IsRegistered && venue.ProfileId == session.ProfileId &&
        plugin.Authentication.GetSnapshot(venue).Status == AuthenticationStatus.Connected &&
        plugin.IdentityProvider.TryGetCurrent(out var identity, out _) && identity == session.Sender;

    private void ObserveTrade()
    {
        if (Session is not { PendingIsMine: true, Pending: { } player } session)
        {
            // Preserve the observation across a failed save and the subsequent
            // reload. It is only valid for the identical reservation version.
            if (!Database.Busy && Database.Error is null && Session is not null)
                attempt = null;
            return;
        }
        if (plugin.Configuration.GetSelectedVenue() is not { } venue || !IsCurrent(venue, session))
            return;

        if (attempt is not { } current || current.Opening != session.OpeningId ||
            current.Version != session.Version || current.Recipient != player.DisplayName)
        {
            // A plugin reload can leave a genuine trade in progress. Do not
            // replay it or infer success from the stored pending state.
            if (!TradeOpen || Plugin.TargetManager.Target is not { } target ||
                Resolve(player, target.GameObjectId) is not { } partner ||
                !GiftInventory.IsTradingWith(partner.EntityId))
                return;
            attempt = current = new(session.OpeningId, session.Version, player.DisplayName, partner.EntityId);
            queueActive = false;
            sawTrade = false;
        }

        // Observe the actual game partner each frame, including very short trades.
        if (TradeOpen && GiftInventory.IsTradingWith(current.EntityId))
            sawTrade = true;
        if (queueActive && dropbox.EnsureNotBusy().Success)
            queueActive = false;
    }

    // All game access stays on the framework thread, including the delayed focus check.
    public void Tick()
    {
        var now = Environment.TickCount64;
        try
        {
            Database.Tick();
            if (reserving && !Database.Busy)
                reserving = cancelRequested = false;
            ObserveTrade();
            if (preparing is { } queued ? now < queued.StartAt : now < nextScan)
                return;
            if (preparing is { } trade)
            {
                preparing = null;
                if (Session is { } trading)
                    StartTrade(trading, trade);
            }

            if (now < nextScan || !CanChange)
                return;
            nextScan = now + 2000;
            var venue = plugin.Configuration.GetSelectedVenue();
            if (venue is null || !venue.IsRegistered ||
                plugin.Authentication.GetSnapshot(venue).Status is not (AuthenticationStatus.Connected or AuthenticationStatus.Expired) ||
                !plugin.IdentityProvider.TryGetCurrent(out var identity, out _) || identity is null ||
                !Database.Matches(venue.ProfileId, identity))
            {
                nearby.Clear();
                return;
            }

            // A reservation remains stable while the giver is verifying a delivery.
            if (SelectionLocked)
                return;
            Database.Refresh(false);
            if (Database.Busy || !tracking || !Database.CanGive)
                return;
            var opening = Database.CurrentOpening;
            if (opening is null || !IsActive(opening) ||
                !Database.Openings.Any(o => o.OpeningId == opening.OpeningId && !o.IsCancelled && o.Version > 0))
            {
                nearby.Clear();
                return;
            }
            Database.EnsureLoaded(opening.OpeningId);
            if (Database.Get(opening.OpeningId) is not { } session || !IsCurrent(venue, session))
            {
                nearby.Clear();
                return;
            }

            var here = AtVenue(opening);
            if (here)
            {
                nearby.Prepare(venue.ProfileId, session.OpeningId);
                nearby.ScanIfDue();
            }
            else
                nearby.Clear();

            if (session.Pending is not null)
                return;
            var changed = false;
            foreach (var arrival in Database.Arrivals)
                if (arrival.OpeningId == session.OpeningId)
                    changed |= session.Observe(arrival.CharacterName, arrival.WorldName);
            changed |= MergeVipArrivals(venue, session);
            if (here)
                foreach (var player in nearby.GetNearby())
                    changed |= session.Observe(player.CharacterName, player.WorldName);
            if (changed)
                Database.Save(session);
        }
        catch (Exception ex)
        {
            preparing = null;
            nearby.Clear();
            nextScan = now + 5000;
            Message = "Could not update gifts. Check the log and verify any trade before retrying.";
            Plugin.Log.Warning(ex, "Opening gift tracking failed.");
        }
    }

    private bool MergeVipArrivals(VenueConnectionConfiguration venue, GiftSession session)
    {
        var vip = plugin.VipArrivals.GetSnapshot(venue);
        if (vip.Status == Vip.VipArrivalManagementStatus.Denied || vip.Context?.Capabilities.CanUseArrival == false)
            return false;
        plugin.EnsureVipArrivalsLoaded(venue);
        plugin.EnsureVipLoaded(venue);
        if (vip.Status is not (Vip.VipArrivalManagementStatus.Ready or Vip.VipArrivalManagementStatus.Loading) ||
            vip.Context is not { Capabilities.CanUseArrival: true } context ||
            context.CurrentOpening?.OpeningId != session.OpeningId ||
            plugin.Vip.GetSnapshot(venue) is not { Status: Vip.VipManagementStatus.Ready, View: { } view })
            return false;

        var changed = false;
        var matches = from arrival in context.Arrivals
                      where arrival.OpeningId == session.OpeningId
                      join character in view.Characters on arrival.LastSeenCharacterId equals character.CharacterId
                      where arrival.VipPlayerId == character.VipPlayerId
                      select character;
        foreach (var character in matches)
            changed |= session.Observe(character.CharacterName, character.WorldName);
        return changed;
    }

    public NearbyGreeterPlayer? Nearby(GiftRecipient player) =>
        nearby.TryGetNearby(player.CharacterName, player.WorldName, out var value) ? value : null;

    private static IPlayerCharacter? Resolve(GiftRecipient player, ulong id) =>
        Plugin.ObjectTable.SearchById(id) is IPlayerCharacter target &&
        target.IsValid() && target.IsTargetable && target.GameObjectId != Plugin.ObjectTable.LocalPlayer?.GameObjectId &&
        target.Name.TextValue.Trim().Equals(player.CharacterName, StringComparison.OrdinalIgnoreCase) &&
        target.HomeWorld.IsValid &&
        target.HomeWorld.Value.Name.ToString().Trim().Equals(player.WorldName, StringComparison.OrdinalIgnoreCase)
            ? target : null;

    public void Target(GiftRecipient player)
    {
        if (Nearby(player) is not { } seen || Resolve(player, seen.GameObjectId) is not { } target)
        {
            Message = $"{player.DisplayName} is no longer available.";
            return;
        }
        Plugin.TargetManager.Target = target;
        Message = null;
    }

    public void PrepareTrade(GiftRecipient player)
    {
        if (!CanChange || !Database.CanGive || Session is not { } session || session.Pending is not null || session.IsSender(player) ||
            Nearby(player) is not { } seen)
            return;
        var trade = new Preparation(player, seen.GameObjectId, Environment.TickCount64 + 1500);
        Message = CheckTrade(session, trade);
        if (Message is not null)
            return;
        Plugin.TargetManager.FocusTarget = Plugin.TargetManager.Target;
        preparing = trade;
    }

    private string? CheckTrade(GiftSession session, Preparation trade, GiftStatus expected = GiftStatus.Waiting)
    {
        if (!CanChange || trade.Player.Status != expected || session != Session ||
            plugin.Configuration.GetSelectedVenue() is not { } venue ||
            !Database.CanGive || !IsCurrent(venue, session) || Database.CurrentOpening is not { } opening ||
            opening.OpeningId != session.OpeningId || !IsActive(opening) || !AtVenue(opening))
            return "Check your character, connection and opening location before trading.";
        if (Plugin.Condition[ConditionFlag.TradeOpen] || plugin.IsGameMacroBusy)
            return "Finish the current trade or macro first.";
        if (Plugin.TargetManager.Target?.GameObjectId != trade.ObjectId ||
            Resolve(trade.Player, trade.ObjectId) is not { } target)
            return $"Keep {trade.Player.DisplayName} targeted until Dropbox starts.";
        if (Plugin.ObjectTable.LocalPlayer is not { } local ||
            !IsNearby(Vector3.DistanceSquared(local.Position, target.Position)))
            return $"Move within {NearbyYalms}y of {trade.Player.DisplayName} to trade.";
        if (dropbox.EnsureNotBusy().Failure is { } failure)
            return failure.Message;
        return GiftInventory.TryRead(out var inventory, out var reason)
            ? session.Bundle.CheckStock(inventory.Gil, inventory.Count) : reason;
    }

    private void StartTrade(GiftSession session, Preparation trade)
    {
        Message = CheckTrade(session, trade);
        if (Message is not null)
            return;
        if (Plugin.TargetManager.FocusTarget?.GameObjectId != trade.ObjectId)
        {
            Message = "The focus target changed. Target the player again.";
            return;
        }

        // Persist the unresolved attempt before handing control to Dropbox. Neither
        // an IPC return nor Dropbox becoming idle proves the recipient got the gift.
        if (!session.TryChange(trade.Player, GiftStatus.AwaitingConfirmation))
            return;
        reserving = true;
        cancelRequested = false;
        Database.Save(session, saved =>
        {
            reserving = false;
            if (!saved.PendingIsMine)
                throw new InvalidOperationException("The database did not reserve the gift for this character.");
            if (cancelRequested)
            {
                cancelRequested = false;
                CancelTrade();
                return;
            }
            // The request may have taken seconds. Re-resolve the exact recipient
            // and repeat all game checks after the database reserved the trade.
            if (saved.Pending is not { } pending || pending.DisplayName != trade.Player.DisplayName ||
                Plugin.TargetManager.FocusTarget?.GameObjectId != trade.ObjectId ||
                CheckTrade(saved, trade with { Player = pending }, GiftStatus.AwaitingConfirmation) is not null ||
                Resolve(pending, trade.ObjectId) is not { } target)
            {
                Message = "Trade checks changed while saving. Dropbox was not started. Choose Cancel gift.";
                return;
            }
            attempt = new(saved.OpeningId, saved.Version, pending.DisplayName, target.EntityId);
            sawTrade = false;
            queueActive = true;
            var result = dropbox.BeginGiftTrade(saved.Bundle);
            if (!result.Success)
                Message = $"{result.Failure!.Message} Verify the trade before retrying.";
        });
    }

    public void CancelTrade()
    {
        if (TradeOpen)
            return;
        if (preparing is not null)
        {
            preparing = null;
            Message = "Gift cancelled before starting Dropbox.";
            return;
        }
        if (reserving)
        {
            cancelRequested = true;
            Message = "Cancelled. Releasing the reservation…";
            return;
        }
        if (!CanChange || !Database.CanGive ||
            Session is not { CanCancelPending: true, Pending: { } player } session)
            return;

        // Never stop another giver's queue or an unrelated local Dropbox task.
        if (session.PendingIsMine && queueActive && attempt is { } current &&
            current.Opening == session.OpeningId && current.Version == session.Version &&
            !dropbox.EnsureNotBusy().Success)
        {
            var stop = dropbox.StopGiftTrade();
            if (!stop.Success || !dropbox.EnsureNotBusy().Success)
            {
                Message = "Dropbox is still active. Stop the queue in /dropbox, then cancel again.";
                return;
            }
        }
        if (TradeOpen || !session.TryChange(player, GiftStatus.Waiting))
            return;
        attempt = null;
        sawTrade = queueActive = false;
        Message = null;
        Database.Save(session, _ => Message = "Gift cancelled. The player is waiting again.");
    }

    public void ConfirmTrade(string tell)
    {
        if (!CanConfirm || Session is not { Pending: { } player } session ||
            plugin.Configuration.GetSelectedVenue() is not { } venue || !IsCurrent(venue, session))
            return;
        if (!GiftTell.TryBuild(player, tell, out var command))
        {
            Message = "Shorten the tell or clear it before confirming. Use a single line.";
            return;
        }
        if (!session.TryChange(player, GiftStatus.Received))
            return;
        Message = null;
        Database.Save(session, saved =>
        {
            attempt = null;
            sawTrade = queueActive = false;
            if (command is not null && plugin.Configuration.GetSelectedVenue() is { } active && IsCurrent(active, saved))
                plugin.SendGiftTell(saved.ProfileId, saved.Sender, command);
        });
    }

    public void ChangeStatus(GiftRecipient player, GiftStatus status)
    {
        if (!CanChange || !Database.CanGive || Session is not { Pending: null } session ||
            status is not (GiftStatus.Excluded or GiftStatus.Waiting) ||
            player.Status is not (GiftStatus.Waiting or GiftStatus.Excluded))
            return;
        if (session.TryChange(player, status))
        {
            Message = null;
            Database.Save(session);
        }
    }
}
