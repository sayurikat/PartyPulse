using PartyPulse.Contracts.Giveaways;
using PartyPulse.Contracts.Vip;
using PartyPulse.Giveaways;

namespace PartyPulse.NavigationTests;

internal static partial class Program
{
    private static readonly GiveawayWinnerSummary Winner = new(
        1, "Prize", "star.bun_42", "𝕮𝖍𝖆𝖔𝖘𝕭𝖚𝖓~⛧", null, default, null, null, null);
    private static readonly VipPlayerSummary WinnerVip = new(
        7, " @Star.Bun_42 ", null, null, 11, "Main Bun", "Shiva", default, default, null, false);
    private static readonly VipCharacterSummary MainBun = new(11, 7, "Main Bun", "Shiva", true);
    private static readonly VipCharacterSummary AltBun = new(12, 7, "Alt O'Bun", "Odin", false);
    private static readonly VipManagementViewResponse WinnerVips = new(
        new(true, false, false, false, false), 0, 0, [], [WinnerVip], [AltBun, MainBun], []);

    private static void WinnerAnnouncementsPreferNearbyLinkedCharacters()
    {
        const string test = nameof(WinnerAnnouncementsPreferNearbyLinkedCharacters);
        var name = GiveawayAnnouncementName.Resolve(Winner, WinnerVips, (view, playerId) =>
        {
            True(ReferenceEquals(WinnerVips, view), test);
            Equal(WinnerVip.VipPlayerId, playerId, test);
            return AltBun.CharacterName;
        });
        Equal("Alt O'Bun", name, test);
        var single = WinnerVips with { Characters = [AltBun, MainBun with { VipPlayerId = 8 }] };
        Equal("Alt O'Bun", GiveawayAnnouncementName.Resolve(Winner, single, UnexpectedScan), test);
    }

    private static void WinnerAnnouncementsUseTheVipDefaultWhenAway()
    {
        const string test = nameof(WinnerAnnouncementsUseTheVipDefaultWhenAway);
        var noDisplay = WinnerVip with { DisplayCharacterName = null, DisplayWorldName = null };
        var unmarked = MainBun with { IsPreferred = false };
        var byId = WinnerVips with { Players = [noDisplay], Characters = [AltBun, unmarked] };
        Equal("Main Bun", GiveawayAnnouncementName.Resolve(Winner, byId, (_, _) => null), test);
        var byFlag = WinnerVips with { Players = [noDisplay with { PreferredCharacterId = null }] };
        Equal("Main Bun", GiveawayAnnouncementName.Resolve(Winner, byFlag, (_, _) => null), test);
        var byDisplay = byId with { Players = [WinnerVip with { PreferredCharacterId = null }] };
        Equal("Main Bun", GiveawayAnnouncementName.Resolve(Winner, byDisplay, (_, _) => null), test);
        var wrongWorld = byDisplay with { Characters = [AltBun, unmarked with { WorldName = "Odin" }] };
        Equal("ChaosBun", GiveawayAnnouncementName.Resolve(Winner, wrongWorld, (_, _) => null), test);
    }

    private static void WinnerAnnouncementsRequireOneVisibleVipMatch()
    {
        const string test = nameof(WinnerAnnouncementsRequireOneVisibleVipMatch);
        VipManagementViewResponse?[] unavailable =
        [
            null,
            WinnerVips with { Capabilities = WinnerVips.Capabilities with { CanView = false } },
            WinnerVips with { Players = [WinnerVip, WinnerVip with { VipPlayerId = 8, DiscordUsername = "star.bun_42" }] },
            WinnerVips with { Players = [WinnerVip with { DiscordUsername = "ChaosBun", DiscordNickname = Winner.DiscordNickname }] },
            WinnerVips with { Players = [WinnerVip with { DiscordUsername = "starbun42" }] },
            WinnerVips with { Characters = [] },
            WinnerVips with { Characters = [MainBun with { CharacterName = "Main Bun\n/say <t>" }] },
        ];
        foreach (var view in unavailable)
            Equal("ChaosBun", GiveawayAnnouncementName.Resolve(Winner, view, UnexpectedScan), test);
    }

    private static string? UnexpectedScan(VipManagementViewResponse view, int playerId) =>
        throw new InvalidOperationException("Only a VIP with multiple linked characters needs a nearby scan.");
}
