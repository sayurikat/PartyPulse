using System;
using System.Collections.Generic;
using System.Linq;

namespace PartyPulse.Gifts;

internal enum GiftOpeningMode { Live, Upcoming, History }

internal sealed record GiftOpeningChoice(long Id, GiftOpening? Opening, GiftOpeningMode Mode, bool HasSession)
{
    // Only the current opening returned by the venue authorizes a live roster. Times from a
    // schedule alone must never make a trade possible.
    public static IReadOnlyList<GiftOpeningChoice> Build(
        DateTimeOffset now,
        GiftOpening? active,
        IEnumerable<GiftOpening> scheduled,
        IEnumerable<(long Id, GiftOpening? Opening)> saved)
    {
        var choices = new Dictionary<long, GiftOpeningChoice>();
        foreach (var (id, opening) in saved)
            choices[id] = new(id, opening, GiftOpeningMode.History, true);
        foreach (var opening in scheduled)
        {
            if (opening.OpeningId <= 0 || opening.OpensAt <= now || opening.ClosesAt <= opening.OpensAt)
                continue;
            var id = opening.OpeningId;
            choices[id] = new(id, opening, GiftOpeningMode.Upcoming, choices.ContainsKey(id));
        }
        if (active is { OpeningId: > 0 } && active.OpensAt <= now && now < active.ClosesAt)
        {
            var id = active.OpeningId;
            choices[id] = new(id, active, GiftOpeningMode.Live, choices.ContainsKey(id));
        }

        return choices.Values.OrderBy(choice => choice.Mode)
            .ThenBy(choice => choice.Mode == GiftOpeningMode.Upcoming ? choice.Opening?.OpensAt : null)
            .ThenByDescending(choice => choice.Opening?.OpensAt)
            .ThenByDescending(choice => choice.Id)
            .ToArray();
    }
}
