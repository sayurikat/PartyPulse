using System;
using System.Linq;
using PartyPulse.Contracts.Giveaways;
using PartyPulse.Contracts.Vip;
using PartyPulse.Services;

namespace PartyPulse.Giveaways;

internal static class GiveawayAnnouncementName
{
    public static string? Resolve(
        GiveawayWinnerSummary winner,
        VipManagementViewResponse? view,
        Func<VipManagementViewResponse, int, string?> findNearbyName)
    {
        if (view is { Capabilities.CanView: true })
        {
            var name = FindCharacterName(view, winner.DiscordUsername, findNearbyName)?.Trim();
            if (!string.IsNullOrEmpty(name) && name.Any(char.IsLetter) &&
                name.All(c => char.IsLetter(c) || c is ' ' or '-' or '\''))
                return name;
        }

        return DiscordNameFormatter.ForAnnouncement(
            winner.DiscordNickname, winner.DiscordDisplayName, winner.DiscordUsername);
    }

    private static string? FindCharacterName(
        VipManagementViewResponse view,
        string username,
        Func<VipManagementViewResponse, int, string?> findNearbyName)
    {
        // The winners endpoint supplies a username, not a Discord ID. This match is for announcements only.
        var handle = Username(username);
        if (handle.Length == 0)
            return null;

        var matches = view.Players
            .Where(player => string.Equals(Username(player.DiscordUsername), handle, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches.Length != 1)
            return null;

        var player = matches[0];
        var characters = view.Characters.Where(c => c.VipPlayerId == player.VipPlayerId).ToArray();
        if (characters.Length == 0)
            return null;
        if (characters.Length == 1)
            return characters[0].CharacterName;

        return findNearbyName(view, player.VipPlayerId) ??
               characters.FirstOrDefault(c => c.CharacterId == player.PreferredCharacterId)?.CharacterName ??
               characters.FirstOrDefault(c => c.IsPreferred)?.CharacterName ??
               characters.FirstOrDefault(c =>
                   string.Equals(c.CharacterName, player.DisplayCharacterName, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(c.WorldName, player.DisplayWorldName, StringComparison.OrdinalIgnoreCase))?.CharacterName;
    }

    private static string Username(string? value)
    {
        var username = value?.Trim() ?? string.Empty;
        return username.StartsWith('@') ? username[1..] : username;
    }
}
