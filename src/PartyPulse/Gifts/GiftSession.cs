using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PartyPulse.Contracts.OpeningGifts;
using PartyPulse.Models;

namespace PartyPulse.Gifts;

internal sealed record GiftOpening(long OpeningId, string? Title, DateTimeOffset OpensAt, DateTimeOffset ClosesAt);

internal sealed record GiftItem(uint ItemId, bool Hq, string Name, int Quantity)
{
    public string Label => $"{Name}{(Hq ? " HQ" : string.Empty)} (#{ItemId})";
}

internal sealed record GiftBundle(int Gil, GiftItem[] Items)
{
    public string? Validate()
    {
        if (Gil < 0)
            return "Gil cannot be negative.";
        if (Items is null || (Gil == 0 && Items.Length == 0))
            return "Choose at least one item or enter a gil amount.";

        var seen = new HashSet<(uint, bool)>();
        foreach (var item in Items)
        {
            if (item is null || item.ItemId <= 1 || item.Quantity <= 0 ||
                string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 256)
                return "Each item needs a positive quantity and a valid item ID.";
            if (!seen.Add((item.ItemId, item.Hq)))
                return $"Choose {item.Label} only once and adjust its quantity.";
        }
        return null;
    }

    public string? CheckStock(uint availableGil, Func<uint, bool, int> count)
    {
        if (Validate() is { } error)
            return error;
        if (Gil > availableGil)
            return $"Need {Gil:N0} gil. You have {availableGil:N0}.";
        foreach (var item in Items)
        {
            var available = count(item.ItemId, item.Hq);
            if (available < item.Quantity)
                return $"Need {item.Quantity:N0} × {item.Label}. You have {available:N0}.";
        }
        return null;
    }

    public override string ToString()
    {
        var parts = Items.Select(item => $"{item.Quantity:N0} × {item.Label}");
        return string.Join("  +  ", Gil > 0 ? parts.Append($"{Gil:N0} gil") : parts);
    }
}

internal enum GiftStatus { Waiting, AwaitingConfirmation, Received, Excluded }

internal sealed class GiftRecipient(string characterName, string worldName)
{
    public string CharacterName { get; } = characterName;
    public string WorldName { get; } = worldName;
    public GiftStatus Status { get; internal set; }
    public DateTimeOffset? ReceivedAt { get; internal set; }
    public string DisplayName => $"{CharacterName} @ {WorldName}";
}

internal sealed class GiftSession(
    Guid profileId, long openingId, PlayerIdentity sender, GiftBundle bundle)
{
    public Guid ProfileId { get; } = profileId;
    public long OpeningId { get; } = openingId;
    public long Version { get; private init; }
    public bool PendingIsMine { get; private init; }
    public bool CanCancelPending { get; private init; }
    public PlayerIdentity Sender { get; } = sender;
    public GiftBundle Bundle { get; private set; } = bundle;

    public Dictionary<string, GiftRecipient> Recipients { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public bool CanEdit => Recipients.Values.All(player => player.Status is GiftStatus.Waiting or GiftStatus.Excluded);

    public SaveGiftSessionRequest ToRequest() => new(
        Version,
        new GiftBundleDto(Bundle.Gil, Bundle.Items.Select(item =>
            new GiftItemDto(item.ItemId, item.Hq, item.Name, item.Quantity)).ToArray()),
        Recipients.Values.Select(player => new GiftRecipientDto(
            player.CharacterName, player.WorldName, player.Status switch
            {
                GiftStatus.Waiting => "waiting",
                GiftStatus.AwaitingConfirmation => "pending",
                GiftStatus.Received => "received",
                GiftStatus.Excluded => "excluded",
                _ => throw new InvalidDataException("Unknown gift status.")
            }, player.ReceivedAt)).ToArray());

    public static GiftSession FromResponse(Guid profileId, PlayerIdentity sender, GiftSessionResponse value)
    {
        if (value?.Opening is not { OpeningId: > 0, Version: > 0 } || value.Bundle?.Items is null ||
            value.Bundle.Items.Any(item => item is null) || value.Recipients is null)
            throw new InvalidDataException("Incomplete gift session.");
        var bundle = new GiftBundle(value.Bundle.Gil, value.Bundle.Items.Select(item =>
            new GiftItem(item.ItemId, item.Hq, item.Name, item.Quantity)).ToArray());
        if (bundle.Validate() is not null)
            throw new InvalidDataException("Invalid gift session.");
        var session = new GiftSession(profileId, value.Opening.OpeningId, sender, bundle)
        {
            Version = value.Opening.Version,
            PendingIsMine = value.PendingIsMine,
            CanCancelPending = value.CanCancelPending
        };
        foreach (var row in value.Recipients)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.CharacterName) || row.CharacterName.Length > 100 ||
                string.IsNullOrWhiteSpace(row.WorldName) || row.WorldName.Length > 50 ||
                (row.ReceivedAt is not null && row.Status != "received"))
                throw new InvalidDataException("Invalid gift recipient.");
            var player = new GiftRecipient(row.CharacterName.Trim(), row.WorldName.Trim())
            {
                Status = row.Status switch
                {
                    "waiting" => GiftStatus.Waiting,
                    "pending" => GiftStatus.AwaitingConfirmation,
                    "received" => GiftStatus.Received,
                    "excluded" => GiftStatus.Excluded,
                    _ => throw new InvalidDataException("Unknown gift status.")
                },
                ReceivedAt = row.ReceivedAt
            };
            if (!session.Recipients.TryAdd($"{player.CharacterName}@{player.WorldName}", player))
                throw new InvalidDataException("Duplicate gift recipient.");
        }
        if (session.Recipients.Values.Count(player => player.Status == GiftStatus.AwaitingConfirmation) > 1)
            throw new InvalidDataException("Multiple unresolved trades.");
        return session;
    }

    public bool TryEdit(GiftBundle bundle)
    {
        if (!CanEdit || bundle.Validate() is not null)
            return false;
        Bundle = bundle;
        return true;
    }

    public GiftRecipient? Pending =>
        Recipients.Values.FirstOrDefault(player => player.Status == GiftStatus.AwaitingConfirmation);

    public bool IsSender(GiftRecipient player) =>
        player.CharacterName.Equals(Sender.CharacterName, StringComparison.OrdinalIgnoreCase) &&
        player.WorldName.Equals(Sender.WorldName, StringComparison.OrdinalIgnoreCase);

    public bool Observe(string name, string world)
    {
        name = name.Trim();
        world = world.Trim();
        if (name.Length == 0 || world.Length == 0 ||
            (name.Equals(Sender.CharacterName, StringComparison.OrdinalIgnoreCase) &&
             world.Equals(Sender.WorldName, StringComparison.OrdinalIgnoreCase)))
            return false;

        var key = $"{name}@{world}";
        return !Recipients.ContainsKey(key) && Recipients.TryAdd(key, new GiftRecipient(name, world));
    }

    public bool TryChange(GiftRecipient player, GiftStatus status)
    {
        if (!Recipients.TryGetValue($"{player.CharacterName}@{player.WorldName}", out var current) ||
            current != player)
            return false;

        var allowed = (player.Status, status) switch
        {
            (GiftStatus.Waiting, GiftStatus.AwaitingConfirmation) => Pending is null && !IsSender(player),
            (GiftStatus.AwaitingConfirmation, GiftStatus.Received or GiftStatus.Waiting) => true,
            (GiftStatus.Waiting, GiftStatus.Excluded) or (GiftStatus.Excluded, GiftStatus.Waiting) => true,
            _ => false,
        };
        if (!allowed)
            return false;
        player.Status = status;
        if (status == GiftStatus.Received)
            player.ReceivedAt = DateTimeOffset.UtcNow;
        return true;
    }
}
