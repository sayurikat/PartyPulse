using PartyPulse.Contracts.PartyFinder;
using PartyPulse.Models;
using PartyPulse.PartyFinder;

namespace PartyPulse
{
    public sealed class Configuration
    {
        public List<VenueConnectionConfiguration> VenueConnections { get; } = [new(Guid.NewGuid())];
    }
}

namespace PartyPulse.Models
{
    public sealed record VenueConnectionConfiguration(Guid ProfileId);
}

namespace PartyPulse.Services
{
    public static class VenueTimeZone
    {
        public static TimeZoneInfo Resolve(VenueConnectionConfiguration venue) => TimeZoneInfo.Utc;
        public static string Format(VenueConnectionConfiguration venue, DateTimeOffset time, string format) =>
            time.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
    }
}

namespace PartyPulse.Contracts.PartyFinder
{
    public sealed record PartyFinderDevSettings(bool Enabled = true);
    public sealed record PartyFinderDevPollResponse(DateTimeOffset? RepostAt, DateTimeOffset? ListingExpiresAt)
    {
        public PartyFinderDevSettings Settings { get; } = new();
        public bool HasActiveListing => true;
    }
    public sealed record PartyFinderDevEventRequest(Guid Id, string Kind, DateTimeOffset At, DateTimeOffset? ExpiresAt);
}

namespace PartyPulse.OpeningPublications
{
    public sealed class OpeningPublicationManagementManager
    {
        public ActivePartyFinderPublication Publication { get; } = new(1, "opening", "Party", DateTimeOffset.MaxValue);
        public DateTimeOffset Now { get; set; }
        public (ActivePartyFinderPublication View, DateTimeOffset EstimatedServerNow) GetSnapshot(
            VenueConnectionConfiguration venue) => (Publication, Now);
    }
}

namespace PartyPulse.PartyFinder
{
    public sealed record ActivePartyFinderPublication(long OpeningId, string PublicationCode, string Text, DateTimeOffset ClosesAt);
    public static class PartyFinderPublicationSelector
    {
        public static ActivePartyFinderPublication Resolve(ActivePartyFinderPublication view, DateTimeOffset now, TimeZoneInfo zone) => view;
    }

    public sealed class PartyFinderCoordinator
    {
        public PartyFinderDevPollResponse? Plan { get; set; }
        public List<string> Events { get; } = [];
        public PartyFinderDevSettings GetSettings(VenueConnectionConfiguration venue) => new();
        public PartyFinderDevPollResponse? GetPlan(VenueConnectionConfiguration venue, long openingId) => Plan;
        public void Report(VenueConnectionConfiguration venue, long openingId, PartyFinderDevEventRequest report) =>
            Events.Add(report.Kind);
    }
}
