using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using PartyPulse.Api;
using PartyPulse.Authentication;
using PartyPulse.Contracts.OpeningPublications;
using PartyPulse.Contracts.PartyFinder;
using PartyPulse.Models;
using PartyPulse.OpeningPublications;
using PartyPulse.Services;

namespace PartyPulse.PartyFinder;

public sealed class PartyFinderCoordinator(
    Configuration configuration,
    AuthenticationManager authentication,
    PartyPulseApiClient apiClient,
    PlayerIdentityProvider identities,
    VenueLocationProvider locations,
    OpeningPublicationManagementManager publications,
    IPluginLog log,
    CancellationToken lifetimeToken)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PlanLifetime = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SettingsInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BackgroundPublicationInterval = TimeSpan.FromMinutes(1);
    private readonly Dictionary<Guid, VenuePolicy> policies = new();
    private readonly Dictionary<(Guid ProfileId, long OpeningId), OpeningState> states = new();
    private readonly PartyFinderStartReminder reminder = new();
    private DateTimeOffset nextDiscoveryAt;

    public PartyFinderDevSettings? GetSettings(VenueConnectionConfiguration venue) =>
        policies.GetValueOrDefault(venue.ProfileId)?.Settings;

    public bool IsSettingsBusy(VenueConnectionConfiguration venue) =>
        policies.GetValueOrDefault(venue.ProfileId)?.Pending is not null;

    public string? GetSettingsMessage(VenueConnectionConfiguration venue) =>
        policies.GetValueOrDefault(venue.ProfileId)?.Message;

    public PartyFinderDevPollResponse? GetPlan(VenueConnectionConfiguration venue, long openingId) =>
        Find(venue, openingId) is { Plan: not null } state &&
        DateTimeOffset.UtcNow - state.PlanReceivedAt <= PlanLifetime
            ? state.Plan
            : null;

    public void EnsureSettingsLoaded(VenueConnectionConfiguration venue)
    {
        var policy = GetPolicy(venue);
        if (policy.Pending is not null || DateTimeOffset.UtcNow < policy.NextLoadAt)
            return;

        StartSettingsRequest(venue, policy, null);
    }

    public void SaveSettings(VenueConnectionConfiguration venue, PartyFinderDevSettings settings)
    {
        var policy = GetPolicy(venue);
        if (policy.Pending is null)
            StartSettingsRequest(venue, policy, settings);
    }

    public void Report(VenueConnectionConfiguration venue, long openingId, PartyFinderDevEventRequest report)
    {
        if (!venue.IsRegistered || lifetimeToken.IsCancellationRequested ||
            !identities.TryGetCurrent(out var identity, out _) || identity is null)
            return;

        var state = GetOrCreate(venue, openingId);
        state.Events.Enqueue((identity, report));
        state.Plan = null;
        state.NextPollAt = default;
    }

    public void Tick(
        PlayerIdentity identity,
        IReadOnlyList<VenueConnectionConfiguration> venues,
        Guid? runningProfileId,
        long? runningOpeningId,
        bool isRecruiting,
        Action<string> notify,
        Action<VenueConnectionConfiguration> ensurePublicationsLoaded)
    {
        var now = DateTimeOffset.UtcNow;
        if (now >= nextDiscoveryAt)
        {
            nextDiscoveryAt = now.Add(PollInterval);
            foreach (var venue in venues)
            {
                var snapshot = publications.GetSnapshot(venue);
                var lastPublicationCheck = snapshot.LastAttemptAt ?? snapshot.ReceivedAt;
                if (lastPublicationCheck is null || now - lastPublicationCheck >= BackgroundPublicationInterval)
                    ensurePublicationsLoaded(venue);
                if (snapshot.View is not { Capabilities.CanUsePartyFinder: true } view)
                    continue;

                var serverNow = snapshot.EstimatedServerNow;
                foreach (var opening in view.Openings.Where(opening =>
                    opening.OpensAt.AddHours(-1) <= serverNow && serverNow < opening.ClosesAt && IsAtOpening(opening)))
                {
                    GetOrCreate(venue, opening.OpeningId).Opening = opening;
                }
            }
        }

        // Managers can edit a venue even when it has no current or scheduled opening.
        foreach (var policy in policies.Values)
        {
            if (policy.Pending is not { IsCompleted: true } pending)
                continue;

            var result = pending.GetAwaiter().GetResult();
            policy.Pending = null;
            // A newer poll can finish while the templates tab is refreshing.
            if (!policy.Saving && policy.RequestRevision != policy.Revision)
                continue;
            if (result.Value is { } settings)
            {
                ApplySettings(policy, settings);
                policy.Message = policy.Saving ? "Party Finder settings saved for all openings." : null;
            }
            else
                policy.Message = result.Failure?.Message;
            policy.Saving = false;
        }

        foreach (var state in states.Values)
        {
            if (state.Pending is { IsCompleted: true })
            {
                state.CompletePending!();
                state.Pending = null;
                state.CompletePending = null;
            }
            if (state.Pending is not null)
                continue;

            if (state.Remind)
            {
                state.Remind = false;
                var snapshot = publications.GetSnapshot(state.Venue);
                var serverNow = snapshot.EstimatedServerNow;
                if (state.Policy.Settings?.NotifyAtVenue == true && !state.Policy.Saving &&
                    !isRecruiting && runningProfileId is null && state.Venue.IsRegistered &&
                    snapshot.View is { Capabilities.CanUsePartyFinder: true } view &&
                    view.Openings.FirstOrDefault(opening => opening.OpeningId == state.OpeningId) is { } reminderOpening &&
                    reminderOpening.OpensAt.AddHours(-1) <= serverNow && serverNow < reminderOpening.ClosesAt &&
                    IsAtOpening(reminderOpening))
                {
                    reminder.TryRemind(state.Venue.VenueId, state.OpeningId, identity, notify, state.Venue.DisplayLabel);
                }
            }

            while (state.Events.TryPeek(out var queued) && queued.Identity != identity)
                state.Events.Dequeue();
            if (state.Events.TryPeek(out var item) && now >= state.NextEventAt)
            {
                SendEvent(state, item.Request, identity);
                continue;
            }

            if (now < state.NextPollAt || state.Policy.Saving)
                continue;

            var atVenue = state.Opening is { } opening &&
                publications.GetSnapshot(state.Venue) is { View.Capabilities.CanUsePartyFinder: true } snapshotAtVenue &&
                opening.OpensAt.AddHours(-1) <= snapshotAtVenue.EstimatedServerNow &&
                snapshotAtVenue.EstimatedServerNow < opening.ClosesAt && IsAtOpening(opening);
            var isRunning = runningProfileId == state.Venue.ProfileId && runningOpeningId == state.OpeningId;
            if (atVenue || isRunning)
            {
                StartPoll(state, identity, atVenue, now);
            }
            else
            {
                state.NextPollAt = now.Add(PollInterval);
            }
        }
    }

    public void Clear()
    {
        policies.Clear();
        states.Clear();
        nextDiscoveryAt = default;
    }

    public void RemoveProfile(Guid profileId)
    {
        policies.Remove(profileId);
        foreach (var key in states.Keys.Where(key => key.ProfileId == profileId).ToArray())
            states.Remove(key);
    }

    private void StartSettingsRequest(VenueConnectionConfiguration venue, VenuePolicy policy, PartyFinderDevSettings? settings)
    {
        if (!identities.TryGetCurrent(out var identity, out _) || identity is null)
            return;

        policy.NextLoadAt = DateTimeOffset.UtcNow.Add(SettingsInterval);
        policy.Saving = settings is not null;
        policy.RequestRevision = policy.Revision;
        policy.Message = policy.Saving ? "Saving Party Finder settings…" : null;
        policy.Pending = SendAsync<PartyFinderDevSettings>(venue, identity,
            policy.Saving ? HttpMethod.Put : HttpMethod.Get, "settings", settings, ValidSettings);
    }

    private void ApplySettings(VenuePolicy policy, PartyFinderDevSettings settings)
    {
        if (policy.Settings == settings && !policy.Saving)
            return;

        policy.Settings = settings;
        policy.Revision++;
        foreach (var state in states.Values)
        {
            if (state.Policy != policy)
                continue;
            state.Plan = null;
            state.Remind = false;
            state.NextPollAt = default;
        }
    }

    private void StartPoll(OpeningState state, PlayerIdentity identity, bool atVenue, DateTimeOffset now)
    {
        state.NextPollAt = now.Add(PollInterval);
        var revision = state.Policy.Revision;
        var request = SendAsync<PartyFinderDevPollResponse>(state.Venue, identity, HttpMethod.Post, $"{state.OpeningId}/poll",
            new PartyFinderDevPollRequest(atVenue), response => response.ServerNow != default && ValidSettings(response.Settings));
        SetPending(state, request, result =>
        {
            if (state.Policy.Saving ||
                (revision != state.Policy.Revision && result.Value?.Settings != state.Policy.Settings))
            {
                // A save or another opening's poll replaced the policy during this request.
                state.NextPollAt = default;
                return;
            }
            if (result.Value is not { } plan)
            {
                state.Plan = null;
                state.NextPollAt = now.Add(SettingsInterval);
                return;
            }

            ApplySettings(state.Policy, plan.Settings);
            state.NextPollAt = now.Add(PollInterval);
            if (state.Events.Count == 0)
            {
                state.Plan = plan;
                state.PlanReceivedAt = DateTimeOffset.UtcNow;
                state.Remind = plan.NotifyToStart && !plan.HasActiveListing;
            }
        });
    }

    private void SendEvent(OpeningState state, PartyFinderDevEventRequest report, PlayerIdentity identity)
    {
        var request = SendAsync<PartyFinderDevEventResponse>(state.Venue, identity, HttpMethod.Post, $"{state.OpeningId}/events",
            report, response => response.Accepted);
        SetPending(state, request, result =>
        {
            if (result.Failure is { Kind: ApiFailureKind.Transport or ApiFailureKind.Unavailable or ApiFailureKind.RateLimited } failure &&
                state.EventAttempts++ < 4)
            {
                state.NextEventAt = DateTimeOffset.UtcNow.Add(failure.RetryAfter ?? PollInterval);
                return;
            }

            state.Events.Dequeue();
            state.EventAttempts = 0;
            state.NextEventAt = default;
            state.NextPollAt = default;
            if (!result.Success)
                log.Debug("Party Finder coordination event was not recorded. Code {Code}.", result.Failure?.Code ?? "UNKNOWN");
        });
    }

    private async Task<ApiResult<T>> SendAsync<T>(VenueConnectionConfiguration venue, PlayerIdentity identity, HttpMethod method,
        string action, object? body, Func<T, bool> validate)
    {
        try
        {
            if (!PartyPulseApiClient.TryCreateBaseUri(configuration.ApiBaseUrl, out var baseUri, out var error))
                return ApiResult<T>.Failed(new(ApiFailureKind.Validation, "INVALID_API_URL", error));

            var token = await authentication.EnsureAccessTokenAsync(venue, identity, configuration.ApiBaseUrl, lifetimeToken);
            if (!token.Success)
                return ApiResult<T>.Failed(token.Failure!);

            return await apiClient.SendAuthorizedAsync(baseUri!, method,
                $"api/v1/dev/party-finder/{action}", token.AccessToken!, body, validate, lifetimeToken);
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
        {
            return ApiResult<T>.Failed(new(ApiFailureKind.Unavailable, "REQUEST_CANCELLED", "PartyPulse is unloading."));
        }
        catch (Exception exception)
        {
            log.Error(exception, "Party Finder coordination request failed.");
            return ApiResult<T>.Failed(new(ApiFailureKind.Unknown, "PF_COORDINATION_REQUEST_FAILED", "The Party Finder coordination request failed."));
        }
    }

    private static void SetPending<T>(OpeningState state, Task<ApiResult<T>> request, Action<ApiResult<T>> complete)
    {
        state.Pending = request;
        state.CompletePending = () => complete(request.GetAwaiter().GetResult());
    }

    private static bool ValidSettings(PartyFinderDevSettings? settings) =>
        settings is { MaximumSpacingMinutes: 0 or >= 10 and <= 60,
            Strategy: PartyFinderDevStrategies.ExpiryOnly or PartyFinderDevStrategies.PredecessorChain or PartyFinderDevStrategies.BalanceAllGaps };

    private bool IsAtOpening(OpeningPublicationOpeningSummary opening) => locations.IsAtOpeningLocation(
        opening.AddressWorldName, opening.AddressCityName, opening.AddressWard, opening.AddressPlot,
        opening.LocationType, opening.OutdoorLocationName, out _);

    private OpeningState? Find(VenueConnectionConfiguration venue, long openingId) =>
        states.GetValueOrDefault((venue.ProfileId, openingId));

    private VenuePolicy GetPolicy(VenueConnectionConfiguration venue)
    {
        if (!policies.TryGetValue(venue.ProfileId, out var policy))
            policies.Add(venue.ProfileId, policy = new());
        return policy;
    }

    private OpeningState GetOrCreate(VenueConnectionConfiguration venue, long openingId)
    {
        var key = (venue.ProfileId, openingId);
        if (!states.TryGetValue(key, out var state))
            states.Add(key, state = new(venue, openingId, GetPolicy(venue)));
        return state;
    }

    private sealed class VenuePolicy
    {
        public PartyFinderDevSettings? Settings;
        public Task<ApiResult<PartyFinderDevSettings>>? Pending;
        public DateTimeOffset NextLoadAt;
        public string? Message;
        public bool Saving;
        public int Revision;
        public int RequestRevision;
    }

    private sealed class OpeningState(VenueConnectionConfiguration venue, long openingId, VenuePolicy policy)
    {
        public VenueConnectionConfiguration Venue { get; } = venue;
        public VenuePolicy Policy { get; } = policy;
        public long OpeningId { get; } = openingId;
        public OpeningPublicationOpeningSummary? Opening;
        public PartyFinderDevPollResponse? Plan;
        public DateTimeOffset PlanReceivedAt;
        public DateTimeOffset NextPollAt;
        public DateTimeOffset NextEventAt;
        public Task? Pending;
        public Action? CompletePending;
        public bool Remind;
        public int EventAttempts;
        public Queue<(PlayerIdentity Identity, PartyFinderDevEventRequest Request)> Events { get; } = new();
    }
}
