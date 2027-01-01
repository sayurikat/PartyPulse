using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace PartyPulse.Gifts;

internal sealed record GiftInventoryItem(uint ItemId, bool Hq, string Name, int StackSize, IReadOnlyList<int> Stacks)
{
    public int Quantity { get; } = Stacks.Sum();

    // Dropbox takes the first matching slots in bag order, even when a later stack is larger.
    public int SlotsFor(int quantity)
    {
        if (quantity <= 0)
            return 0;

        for (var i = 0; i < Stacks.Count; i++)
        {
            quantity -= Stacks[i];
            if (quantity <= 0)
                return i + 1;
        }

        return int.MaxValue;
    }
}

internal sealed record GiftInventory(uint Gil, IReadOnlyList<GiftInventoryItem> Items)
{
    private static readonly InventoryType[] Bags =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
        InventoryType.Crystals,
    ];

    public int Count(uint itemId, bool hq) =>
        Items.FirstOrDefault(item => item.ItemId == itemId && item.Hq == hq)?.Quantity ?? 0;

    public static unsafe bool IsTradingWith(uint entityId)
    {
        var manager = InventoryManager.Instance();
        return manager != null && entityId != 0 && manager->TradePartnerEntityId == entityId;
    }

    public static unsafe bool TryRead(out GiftInventory inventory, out string reason)
    {
        inventory = new GiftInventory(0, []);
        reason = "Your inventory is still loading.";
        if (!Plugin.ClientState.IsLoggedIn || !Plugin.PlayerState.IsLoaded)
            return false;

        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
                return false;

            var stacks = new Dictionary<(uint ItemId, bool Hq), List<int>>();
            foreach (var bag in Bags)
            {
                var container = manager->GetInventoryContainer(bag);
                if (container == null || !container->IsLoaded || container->Items == null || container->Size <= 0)
                    return false;

                for (var slot = 0; slot < container->Size; slot++)
                {
                    ref var item = ref container->Items[slot];
                    if (item.IsSymbolic || item.ItemId <= 1 || item.Quantity <= 0 || item.GlamourId != 0 ||
                        item.SpiritbondOrCollectability != 0 || (item.Flags & InventoryItem.ItemFlags.Collectable) != 0)
                        continue;

                    var key = (item.GetBaseItemId(), (item.Flags & InventoryItem.ItemFlags.HighQuality) != 0);
                    if (!stacks.TryGetValue(key, out var quantities))
                        stacks[key] = quantities = [];
                    quantities.Add(item.Quantity);
                }
            }

            var sheet = Plugin.DataManager.GetExcelSheet<Item>();
            var items = new List<GiftInventoryItem>();
            foreach (var (key, quantities) in stacks)
            {
                if (!sheet.TryGetRow(key.ItemId, out var row) || row.IsUntradable)
                    continue;

                items.Add(new GiftInventoryItem(key.ItemId, key.Hq, row.Name.ToString(), (int)row.StackSize, quantities));
            }

            inventory = new GiftInventory(manager->GetGil(),
                items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Hq).ToArray());
            reason = string.Empty;
            return true;
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "Could not read inventory for opening gifts.");
            reason = "Could not read your inventory. Refresh before trading.";
            return false;
        }
    }
}
