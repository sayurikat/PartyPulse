using System.Text.Json;
using PartyPulse.Contracts.OpeningGifts;
using PartyPulse.Gifts;
using PartyPulse.Models;

namespace PartyPulse.NavigationTests;

internal static partial class Program
{
    private static readonly GiftItem Cookie = new(1234, false, "Cookie", 2);
    private static readonly PlayerIdentity Sender = new("Gift Sender", "Shiva");

    private static void GiftTellUsesConfirmedRecipient()
    {
        const string test = nameof(GiftTellUsesConfirmedRecipient);
        var guest = new GiftRecipient("First O'Guest", "Odin");
        True(GiftTell.TryBuild(guest, "  ", out var empty) && empty is null, test);
        True(GiftTell.TryBuild(guest, "  Thanks for coming! ", out var command), test);
        Equal("/tell First O'Guest@Odin Thanks for coming!", command, test);
        False(GiftTell.TryBuild(guest, "Hi!\n/say more", out _), test);
        False(GiftTell.TryBuild(guest, new string('ø', 90), out _), test);
        False(GiftTell.TryBuild(new("First Guest", "Odin Other"), "Hi", out _), test);
    }

    private static GiftSession NewSession() => new(Guid.NewGuid(), 42, Sender,
        new GiftBundle(500, [Cookie, Cookie with { Hq = true, Quantity = 1 }]));

    private static void GiftBundleRequiresValidContents()
    {
        const string test = nameof(GiftBundleRequiresValidContents);
        True(new GiftBundle(1, []).Validate() is null, test);
        True(new GiftBundle(0, [Cookie]).Validate() is null, test);
        True(new GiftBundle(0, []).Validate() is not null, test);
        True(new GiftBundle(-1, [Cookie]).Validate() is not null, test);
        True(new GiftBundle(10, [Cookie with { ItemId = 1 }]).Validate() is not null, test);
        True(new GiftBundle(10, [Cookie with { Quantity = 0 }]).Validate() is not null, test);
        True(new GiftBundle(10, [Cookie with { Name = "  " }]).Validate() is not null, test);
        True(new GiftBundle(10, [Cookie with { Name = new string('x', 257) }]).Validate() is not null, test);
        True(new GiftBundle(0, [Cookie, Cookie with { Name = "Renamed", Quantity = 1 }]).Validate() is not null, test);
    }

    private static void GiftBundleChecksStockByQuality()
    {
        const string test = nameof(GiftBundleChecksStockByQuality);
        var bundle = NewSession().Bundle;
        static int ExactStock(uint id, bool hq) => id == Cookie.ItemId ? (hq ? 1 : 2) : 0;
        True(bundle.CheckStock(500, ExactStock) is null, test);
        True(bundle.CheckStock(499, ExactStock) is not null, test);
        True(bundle.CheckStock(500, (_, hq) => hq ? 0 : 99) is not null, test);
        True(bundle.CheckStock(500, (_, hq) => hq ? 99 : 1) is not null, test);
        var mixed = new GiftBundle(0, [Cookie, new GiftItem(5678, false, "Cake", 1)]);
        True(mixed.CheckStock(0, ExactStock) is not null, test);
        True(mixed.CheckStock(0, (id, hq) => id == 5678 ? 1 : ExactStock(id, hq)) is null, test);
    }

    private static void GiftRecipientsUseNameAndHomeWorld()
    {
        const string test = nameof(GiftRecipientsUseNameAndHomeWorld);
        var session = NewSession();
        False(session.Observe(" GIFT SENDER ", "shiva"), test);
        False(session.Observe(" ", "Shiva"), test);
        False(session.Observe("First Guest", " "), test);
        True(session.Observe(" First Guest ", " Odin "), test);
        False(session.Observe("first GUEST", "ODIN"), test);
        True(session.Observe("First Guest", "Shiva"), test);
        Equal(2, session.Recipients.Count, test);
        Equal("First Guest @ Odin", session.Recipients["FIRST GUEST@odin"].DisplayName, test);
    }

    private static void GiftReceiptRequiresConfirmation()
    {
        const string test = nameof(GiftReceiptRequiresConfirmation);
        var session = NewSession();
        session.Observe("First Guest", "Odin");
        session.Observe("Next Guest", "Odin");
        var first = session.Recipients["First Guest@Odin"];
        var next = session.Recipients["Next Guest@Odin"];
        Equal(GiftStatus.Waiting, first.Status, test);
        False(session.TryChange(new GiftRecipient("First Guest", "Odin"), GiftStatus.AwaitingConfirmation), test);
        False(session.TryChange(first, GiftStatus.Received), test);
        True(session.TryChange(first, GiftStatus.AwaitingConfirmation), test);
        Equal(first, session.Pending, test);
        False(session.TryChange(first, GiftStatus.Excluded), test);
        False(session.TryChange(next, GiftStatus.AwaitingConfirmation), test);
        True(session.TryChange(first, GiftStatus.Received), test);
        True(session.Pending is null, test);
        False(session.Observe("first guest", "ODIN"), test);
        foreach (var status in Enum.GetValues<GiftStatus>())
            False(session.TryChange(first, status), test);
        Equal(GiftStatus.Received, first.Status, test);
        True(session.TryChange(next, GiftStatus.AwaitingConfirmation), test);
    }

    private static void GiftExclusionIsReversible()
    {
        const string test = nameof(GiftExclusionIsReversible);
        var session = NewSession();
        session.Observe("First Guest", "Odin");
        var guest = session.Recipients.Values.Single();
        True(session.TryChange(guest, GiftStatus.Excluded), test);
        False(session.Observe("First Guest", "Odin"), test);
        False(session.TryChange(guest, GiftStatus.AwaitingConfirmation), test);
        True(session.TryChange(guest, GiftStatus.Waiting), test);
        True(session.TryChange(guest, GiftStatus.AwaitingConfirmation), test);
    }

    private static void GiftCanOnlyChangeBeforeDelivery()
    {
        const string test = nameof(GiftCanOnlyChangeBeforeDelivery);
        var session = NewSession();
        session.Observe("First Guest", "Odin");
        var guest = session.Recipients.Values.Single();
        False(session.TryEdit(new GiftBundle(0, [])), test);
        True(session.TryEdit(new GiftBundle(0, [Cookie])), test);
        True(session.TryChange(guest, GiftStatus.AwaitingConfirmation), test);
        False(session.TryEdit(new GiftBundle(10, [])), test);
        True(session.TryChange(guest, GiftStatus.Received), test);
        False(session.TryEdit(new GiftBundle(10, [])), test);
        Equal(Cookie, session.Bundle.Items.Single(), test);
        Equal(0, session.Bundle.Gil, test);
    }

    private static readonly DateTimeOffset GiftStart = new(2026, 12, 23, 23, 30, 0, TimeSpan.FromHours(1));

    private static GiftSessionResponse GiftResponse(SaveGiftSessionRequest request, long version = 1) =>
        new(new GiftOpeningDto(42, "Winter party", GiftStart, GiftStart.AddHours(4), false, version),
            request.Bundle, request.Recipients);

    private static T GiftRoundTrip<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;

    private static void GiftRequestUsesLastAcknowledgedVersion()
    {
        const string test = nameof(GiftRequestUsesLastAcknowledgedVersion);
        var session = NewSession();
        var create = GiftRoundTrip(session.ToRequest());
        Equal(0L, create.ExpectedVersion, test);
        Equal(0, create.Recipients.Count, test);
        Equal(500, create.Bundle.Gil, test);
        Equal(new GiftItemDto(1234, false, "Cookie", 2), create.Bundle.Items[0], test);
        Equal(new GiftItemDto(1234, true, "Cookie", 1), create.Bundle.Items[1], test);

        const long version = (long)int.MaxValue + 7;
        var saved = GiftSession.FromResponse(session.ProfileId, Sender, GiftResponse(create, version));
        Equal(version, saved.Version, test);
        True(saved.Observe("First Guest", "Odin"), test);
        True(saved.TryEdit(new GiftBundle(10, [])), test);
        var update = saved.ToRequest();
        Equal(version, update.ExpectedVersion, test);
        Equal("waiting", update.Recipients.Single().Status, test);
        Equal(10, update.Bundle.Gil, test);
        Equal(version, saved.ToRequest().ExpectedVersion, test);
        var acknowledged = GiftSession.FromResponse(session.ProfileId, Sender, GiftResponse(update, version + 1));
        Equal(version + 1, acknowledged.ToRequest().ExpectedVersion, test);
        Equal(version, update.ExpectedVersion, test);
    }

    private static void GiftResponseRestoresPendingTrade()
    {
        const string test = nameof(GiftResponseRestoresPendingTrade);
        var session = NewSession();
        session.Observe("First Guest", "Odin");
        session.Observe("First Guest", "Shiva");
        session.Observe("Another Guest", "Odin");
        True(session.TryChange(session.Recipients["First Guest@Odin"], GiftStatus.AwaitingConfirmation), test);
        True(session.TryChange(session.Recipients["Another Guest@Odin"], GiftStatus.Excluded), test);
        var request = GiftRoundTrip(session.ToRequest());
        Equal("pending", request.Recipients.Single(row => row.CharacterName == "First Guest" && row.WorldName == "Odin").Status, test);
        Equal("excluded", request.Recipients.Single(row => row.CharacterName == "Another Guest").Status, test);
        var restored = GiftSession.FromResponse(session.ProfileId, Sender, GiftRoundTrip(GiftResponse(request)));
        Equal(session.ProfileId, restored.ProfileId, test);
        Equal(session.OpeningId, restored.OpeningId, test);
        Equal(Sender, restored.Sender, test);
        True(session.Bundle.Items.SequenceEqual(restored.Bundle.Items), test);
        Equal(GiftStatus.Excluded, restored.Recipients["another guest@odin"].Status, test);
        var first = restored.Recipients["first guest@ODIN"];
        Equal(first, restored.Pending, test);
        True(first.ReceivedAt is null, test);
        False(restored.CanEdit, test);
        False(restored.TryChange(restored.Recipients["First Guest@Shiva"], GiftStatus.AwaitingConfirmation), test);
        True(restored.TryChange(first, GiftStatus.Waiting), test);
        True(restored.CanEdit, test);
        True(restored.TryChange(first, GiftStatus.AwaitingConfirmation), test);
        var before = DateTimeOffset.UtcNow;
        True(restored.TryChange(first, GiftStatus.Received), test);
        True(first.ReceivedAt >= before && first.ReceivedAt <= DateTimeOffset.UtcNow, test);
        var confirmed = GiftSession.FromResponse(session.ProfileId, Sender, GiftRoundTrip(GiftResponse(restored.ToRequest(), 2)));
        True(confirmed.Pending is null, test);
        Equal(GiftStatus.Received, confirmed.Recipients["First Guest@Odin"].Status, test);
        Equal(first.ReceivedAt, confirmed.Recipients["First Guest@Odin"].ReceivedAt, test);
        True(confirmed.Recipients["Another Guest@Odin"].ReceivedAt is null, test);
        False(confirmed.Observe("FIRST GUEST", "Odin"), test);
        False(confirmed.CanEdit, test);
    }

    private static void GiftHistoryPreservesReceipts()
    {
        const string test = nameof(GiftHistoryPreservesReceipts);
        var response = GiftResponse(NewSession().ToRequest());
        var delivery = GiftStart.AddHours(2).ToUniversalTime();
        var history = GiftRoundTrip(response with
        {
            Opening = response.Opening with { Title = null, IsCancelled = true },
            Recipients =
            [
                new("First Guest", "Odin", "received", null),
                new("Other Guest", "Shiva", "received", delivery)
            ]
        });
        True(history.Opening.IsCancelled && history.Opening.Title is null, test);
        Equal(GiftStart, history.Opening.OpensAt, test);
        Equal(GiftStart.AddHours(4), history.Opening.ClosesAt, test);
        var session = GiftSession.FromResponse(Guid.NewGuid(), Sender, history);
        var legacy = session.Recipients["First Guest@Odin"];
        Equal(GiftStatus.Received, legacy.Status, test);
        True(legacy.ReceivedAt is null, test);
        False(session.TryChange(legacy, GiftStatus.AwaitingConfirmation), test);
        Equal(delivery, session.Recipients["Other Guest@Shiva"].ReceivedAt, test);
        True(history.Recipients.SequenceEqual(session.ToRequest().Recipients), test);
    }

    private static void RejectGiftResponse(GiftSessionResponse response, string test)
    {
        try
        {
            GiftSession.FromResponse(Guid.NewGuid(), Sender, response);
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException($"{test} accepted an invalid gift session.");
    }

    private static void GiftResponseRejectsInvalidSession()
    {
        const string test = nameof(GiftResponseRejectsInvalidSession);
        var response = GiftResponse(NewSession().ToRequest());
        RejectGiftResponse(null!, test);
        RejectGiftResponse(response with { Opening = null! }, test);
        RejectGiftResponse(response with { Bundle = null! }, test);
        RejectGiftResponse(response with { Bundle = new GiftBundleDto(10, null!) }, test);
        RejectGiftResponse(response with { Opening = response.Opening with { Version = 0 } }, test);
        RejectGiftResponse(response with { Opening = response.Opening with { OpeningId = 0 } }, test);
        RejectGiftResponse(response with { Bundle = new GiftBundleDto(0, []) }, test);
        RejectGiftResponse(response with { Bundle = new GiftBundleDto(0, [null!]) }, test);
        RejectGiftResponse(response with { Bundle = new GiftBundleDto(0, [response.Bundle.Items[0], response.Bundle.Items[0]]) }, test);
        RejectGiftResponse(response with { Recipients = null! }, test);
    }

    private static void GiftResponseRejectsInvalidRecipients()
    {
        const string test = nameof(GiftResponseRejectsInvalidRecipients);
        var response = GiftResponse(NewSession().ToRequest());
        var guest = new GiftRecipientDto("First Guest", "Odin", "pending", null);
        void Reject(params GiftRecipientDto[] players) => RejectGiftResponse(response with { Recipients = players }, test);

        Reject((GiftRecipientDto)null!);
        Reject(guest with { CharacterName = " " });
        Reject(guest with { CharacterName = new string('x', 101) });
        Reject(guest with { WorldName = new string('x', 51) });
        Reject(guest with { WorldName = null! });
        var shared = GiftSession.FromResponse(Guid.NewGuid(), Sender, response with
        {
            Recipients = [guest with { CharacterName = " GIFT SENDER ", WorldName = "shiva", Status = "waiting" }]
        });
        var self = shared.Recipients.Values.Single();
        True(shared.IsSender(self), test);
        False(shared.TryChange(self, GiftStatus.AwaitingConfirmation), test);
        Reject(guest with { Status = "sent" });
        Reject(guest with { ReceivedAt = GiftStart });
        Reject(guest, guest with { CharacterName = " first GUEST ", WorldName = "ODIN", Status = "waiting" });
        Reject(guest, guest with { WorldName = "Shiva" });
    }

    private static void GiftOpeningChoicesMergeAndOrderSessions()
    {
        const string test = nameof(GiftOpeningChoicesMergeAndOrderSessions);
        var now = GiftStart;
        GiftOpening At(long id, int days) => new(id, $"Opening {id}", now.AddDays(days), now.AddDays(days).AddHours(4));
        var live = At(42, 0);
        var next = At(43, 1);
        var later = At(44, 2);
        var recent = At(41, -1);
        var older = At(40, -3);
        var choices = GiftOpeningChoice.Build(now, live, [later, next, live, recent],
            [(40, older), (43, next with { Title = "Old title" }), (41, recent), (42, live)]);
        True(choices.Select(choice => choice.Id).SequenceEqual([42L, 43, 44, 41, 40]), test);
        Equal(new GiftOpeningChoice(42, live, GiftOpeningMode.Live, true), choices[0], test);
        Equal(new GiftOpeningChoice(43, next, GiftOpeningMode.Upcoming, true), choices[1], test);
        Equal(new GiftOpeningChoice(44, later, GiftOpeningMode.Upcoming, false), choices[2], test);
        Equal(new GiftOpeningChoice(41, recent, GiftOpeningMode.History, true), choices[3], test);
        Equal(new GiftOpeningChoice(40, older, GiftOpeningMode.History, true), choices[4], test);
    }

    private static void GiftOpeningRequiresLiveGreeterContext()
    {
        const string test = nameof(GiftOpeningRequiresLiveGreeterContext);
        var opening = new GiftOpening(42, null, GiftStart, GiftStart.AddHours(4));
        var before = GiftStart.AddTicks(-1);
        var upcoming = GiftOpeningChoice.Build(before, opening, [opening], []);
        Equal(GiftOpeningMode.Upcoming, upcoming.Single().Mode, test);
        Equal(0, GiftOpeningChoice.Build(GiftStart, null, [opening], []).Count, test);
        var unsynced = GiftOpeningChoice.Build(GiftStart, null, [opening], [(42, opening)]);
        Equal(GiftOpeningMode.History, unsynced.Single().Mode, test);
        var current = GiftOpeningChoice.Build(GiftStart.ToUniversalTime(), opening, [], []);
        Equal(new GiftOpeningChoice(42, opening, GiftOpeningMode.Live, false), current.Single(), test);
        var closed = GiftOpeningChoice.Build(opening.ClosesAt, opening, [opening], [(42, opening)]);
        Equal(GiftOpeningMode.History, closed.Single().Mode, test);
        Equal(0, GiftOpeningChoice.Build(before, null,
            [opening with { OpeningId = 0 }, opening with { ClosesAt = GiftStart }], []).Count, test);
    }
}
