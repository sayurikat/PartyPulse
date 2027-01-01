using PartyPulse.Api;
using PartyPulse.Contracts.PartyFinder;
using PartyPulse.Models;
using PartyPulse.PartyFinder;
using PartyPulse.Services;
using static System.Net.Http.HttpMethod;

var enabled = new PartyFinderDevSettings(true, PartyFinderDevStrategies.BalanceAllGaps, 30, false);
var remindersOnly = enabled with { Enabled = false, NotifyAtVenue = true };
var now = DateTimeOffset.UtcNow;
var first = new PartyFinderDevPollResponse(enabled, now, now.AddMinutes(10), now.AddMinutes(55), false, true);
var second = first with { RepostAt = now.AddMinutes(24) };
var reminder = new PartyFinderDevPollResponse(remindersOnly, now, null, null, true, false);

{
    var f = new Fixture();
    var other = Fixture.Venue(2);
    f.Coordinator.EnsureSettingsLoaded(f.Home);
    f.Coordinator.EnsureSettingsLoaded(other);
    Check(f.Coordinator.IsSettingsBusy(f.Home), "Settings should load without openings.");
    f.Api.Reply(other, Get, "settings", null, enabled);
    f.Api.Reply(f.Home, Get, "settings", null, remindersOnly);
    f.Tick();
    Check(f.Coordinator.GetSettings(f.Home) == remindersOnly && f.Coordinator.GetSettings(other) == enabled,
        "Profiles shared settings.");
    var edited = enabled with { MaximumSpacingMinutes = 15 };
    f.Coordinator.SaveSettings(f.Home, edited);
    f.Api.Reply(f.Home, Put, "settings", edited, edited);
    f.Tick();
    Check(f.Coordinator.GetSettings(f.Home) == edited && !f.Coordinator.IsSettingsBusy(f.Home) &&
        !string.IsNullOrEmpty(f.Coordinator.GetSettingsMessage(f.Home)), "Save without an opening did not finish.");
    f.Coordinator.RemoveProfile(f.Home.ProfileId);
    Check(f.Coordinator.GetSettings(f.Home) is null && f.Coordinator.GetSettings(other) == enabled,
        "Removing one profile affected another.");
    Console.WriteLine("Passed venue settings without openings and profile isolation.");
}

{
    var f = new Fixture(10);
    f.Coordinator.EnsureSettingsLoaded(f.Home);
    f.Tick();
    f.PollReply(10, first);
    f.Tick();
    f.Api.Reply(f.Home, Get, "settings", null, remindersOnly);
    f.Tick();
    Check(f.Coordinator.GetSettings(f.Home) == enabled && f.Plan(10) == first &&
        !f.Coordinator.IsSettingsBusy(f.Home), "An older settings read displaced a newer poll.");
    Console.WriteLine("Passed late settings read during opening poll.");
}

{
    var f = new Fixture(10, 20);
    f.Tick();
    f.PollReply(10, first);
    f.PollReply(20, second);
    f.Tick();
    Check(f.Coordinator.GetSettings(f.Home) == enabled && f.Plan(10) == first && f.Plan(20) == second,
        "Opening plans must stay distinct under one venue policy.");
    var removed = new PartyFinderDevEventRequest(Guid.NewGuid(), PartyFinderDevEventKinds.Removed, now);
    f.Coordinator.Report(f.Home, 10, removed);
    Check(f.Plan(10) is null && f.Plan(20) == second, "An opening event cleared the wrong plan.");
    var stopped = new PartyFinderDevEventRequest(Guid.NewGuid(), PartyFinderDevEventKinds.Stopped, now);
    f.Coordinator.Report(f.Home, 20, stopped);
    f.Tick();
    f.Api.Reply(f.Home, Post, "20/events", stopped, new PartyFinderDevEventResponse(true));
    f.Api.Reply(f.Home, Post, "10/events", removed, new PartyFinderDevEventResponse(true));
    f.Tick();
    Console.WriteLine("Passed shared policy and opening-specific plans and events.");
}

{
    var f = new Fixture(10, 20);
    f.Tick();
    f.PollReply(10, reminder);
    f.Tick();
    var before = f.Notices.Count;
    f.Coordinator.SaveSettings(f.Home, enabled);
    f.Api.Reply(f.Home, Put, "settings", enabled, enabled);
    f.Tick();
    Check(f.Coordinator.GetSettings(f.Home) == enabled && f.Plan(10) is null, "Saved policy left a stale plan.");
    f.PollReply(20, reminder); // This request started before the save.
    f.Tick();
    Check(f.Coordinator.GetSettings(f.Home) == enabled && f.Plan(20) is null && f.Notices.Count == before,
        "A late poll restored the old policy, plan or reminder.");
    Console.WriteLine("Passed stale poll after a venue save.");
}

{
    var f = new Fixture(10, 20);
    foreach (var (name, expected) in new[] { ("First", 2), ("Second", 4), ("First", 4) })
    {
        f.Coordinator.Clear(); // The plugin clears the coordinator on character changes.
        f.Identities.Identity = new(name, "World");
        f.Tick();
        f.PollReply(10, reminder);
        f.PollReply(20, reminder);
        f.Tick();
        Check(f.Notices.Count == expected, $"Wrong reminder count for {name} with coordination disabled.");
    }
    Console.WriteLine("Passed one reminder per opening and character with coordination disabled.");
}

static void Check(bool result, string error)
{
    if (!result)
        throw new InvalidOperationException(error);
}

internal sealed class Fixture
{
    public VenueConnectionConfiguration Home { get; } = Venue(1);
    public PlayerIdentityProvider Identities { get; } = new();
    public PartyPulseApiClient Api { get; } = new();
    public PartyFinderCoordinator Coordinator { get; }
    public List<string> Notices { get; } = [];

    public Fixture(params long[] openings) =>
        Coordinator = new(new(), new(), Api, Identities, new(), new(openings), new(), CancellationToken.None);

    public static VenueConnectionConfiguration Venue(int id) => new() { VenueId = id, DeviceId = id, RefreshToken = "fake" };
    public void Tick() => Coordinator.Tick(Identities.Identity, [Home], null, null, false, Notices.Add, _ => { });
    public void PollReply(long id, PartyFinderDevPollResponse plan) =>
        Api.Reply(Home, Post, $"{id}/poll", new PartyFinderDevPollRequest(true), plan);
    public PartyFinderDevPollResponse? Plan(long id) => Coordinator.GetPlan(Home, id);
}
