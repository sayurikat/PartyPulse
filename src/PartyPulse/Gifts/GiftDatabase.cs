using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using PartyPulse.Api;
using PartyPulse.Contracts.OpeningGifts;
using PartyPulse.Models;

namespace PartyPulse.Gifts;

// Only one request runs at a time. Apply responses on the framework thread,
// so a save acknowledgement can safely trigger the final target checks.
internal sealed class GiftDatabase(Plugin plugin, PartyPulseApiClient api)
{
    private const string Route = "api/v1/dev/gifts";
    private readonly Dictionary<long, GiftSession> sessions = [];
    private readonly Dictionary<long, GiftOpeningDto> openings = [];
    private VenueConnectionConfiguration? venue;
    private PlayerIdentity? sender;
    private Task? pending;
    private Action? complete;
    private long nextRefresh;
    private GiftOpeningListResponse? access;

    public bool CanCreate => access?.CanCreate == true;
    public bool CanGive => access?.CanGive == true;
    public GreeterOpeningSummary? CurrentOpening => access?.CurrentOpening;
    public IReadOnlyList<GiftArrivalDto> Arrivals => access?.Arrivals ?? [];
    public IReadOnlyCollection<GiftOpeningDto> Openings => openings.Values;
    public bool Busy => pending is not null;
    public string? Error { get; private set; }
    public bool Ready { get; private set; }
    public bool Matches(Guid profile, PlayerIdentity identity) => venue?.ProfileId == profile && identity == sender;
    public GiftSession? Get(long id) => sessions.GetValueOrDefault(id);

    public void Bind(VenueConnectionConfiguration current, PlayerIdentity identity)
    {
        if (Matches(current.ProfileId, identity))
            return;
        // Dropping the old callback prevents a previous character's reply
        // from starting Dropbox after a logout or venue switch.
        pending = null;
        complete = null;
        venue = current;
        sender = identity;
        access = null;
        sessions.Clear();
        openings.Clear();
        Ready = false;
        Refresh();
    }

    public void Refresh(bool force = true)
    {
        if (Busy || venue is null || (!force && ((Error is not null && access is not null) || Environment.TickCount64 < nextRefresh)))
            return;
        if (force)
        {
            Error = null;
            sessions.Clear();
            Ready = false;
        }
        nextRefresh = Environment.TickCount64 + (CanGive && CurrentOpening is not null ? 10_000 : 30_000);
        Start<GiftOpeningListResponse>(HttpMethod.Get, Route, null, response =>
        {
            Error = null;
            if (access?.CanGive != response.CanGive || access?.CanCreate != response.CanCreate)
                sessions.Clear();
            access = response;
            openings.Clear();
            foreach (var opening in response.Openings)
                openings.Add(opening.OpeningId, opening);
            foreach (var (id, session) in sessions.ToArray())
                if (openings.GetValueOrDefault(id)?.Version != session.Version)
                    sessions.Remove(id);
            Ready = true;
        });
    }

    public void EnsureLoaded(long id)
    {
        if (Ready && !Busy && Error is null && !sessions.ContainsKey(id) &&
            openings.GetValueOrDefault(id) is { Version: > 0 })
            RequestSession(id, null, null);
    }

    public void Save(GiftSession session, Action<GiftSession>? onSaved = null)
    {
        if (!Ready || Busy || Error is not null || !Matches(session.ProfileId, session.Sender))
            return;
        RequestSession(session.OpeningId, session.ToRequest(), onSaved);
    }

    private void RequestSession(long id, SaveGiftSessionRequest? save, Action<GiftSession>? onSaved)
    {
        Start<GiftSessionResponse>(save is null ? HttpMethod.Get : HttpMethod.Put, $"{Route}/{id}", save, response =>
        {
            if (response.Opening.OpeningId != id || (save is not null &&
                (response.Opening.Version != save.ExpectedVersion + 1 || response.Opening.IsCancelled ||
                 response.Bundle.Gil != save.Bundle.Gil || !response.Bundle.Items.SequenceEqual(save.Bundle.Items) ||
                 !response.Recipients.SequenceEqual(save.Recipients))))
                throw new InvalidOperationException("Gift session acknowledgement did not match the request.");
            var session = GiftSession.FromResponse(venue!.ProfileId, sender!, response);
            sessions[id] = session;
            openings[id] = response.Opening;
            onSaved?.Invoke(session);
        });
    }

    public void Tick()
    {
        if (pending is not { IsCompleted: true })
            return;
        var apply = complete!;
        pending = null;
        complete = null;
        try { apply(); }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Opening gift synchronization failed.");
            Error = "Could not verify the gift session. Refresh and check delivery before retrying.";
        }
    }

    private void Start<T>(HttpMethod method, string route, object? body, Action<T> apply)
    {
        var task = SendAsync<T>(venue!, sender!, method, route, body);
        pending = task;
        complete = () =>
        {
            var result = task.GetAwaiter().GetResult();
            if (result.Success && result.Value is { } value)
                apply(value);
            else
            {
                if (result.Failure?.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
                {
                    access = null;
                    Ready = false;
                    sessions.Clear();
                    openings.Clear();
                }
                Error = result.Failure?.Message ?? "Gift synchronization failed. Refresh to reload the database.";
            }
        };
    }

    private async Task<ApiResult<T>> SendAsync<T>(VenueConnectionConfiguration current, PlayerIdentity identity,
        HttpMethod method, string route, object? body)
    {
        var url = plugin.Configuration.ApiBaseUrl;
        if (!PartyPulseApiClient.TryCreateBaseUri(url, out var baseUri, out var error))
            return ApiResult<T>.Failed(new(ApiFailureKind.Validation, "INVALID_API_URL", error));
        var token = await plugin.Authentication.EnsureAccessTokenAsync(current, identity, url, plugin.LifetimeToken);
        if (!token.Success)
            return ApiResult<T>.Failed(token.Failure!);
        return await api.SendAuthorizedAsync<T>(baseUri!, method, route, token.AccessToken!, body,
            value => value is not null, plugin.LifetimeToken);
    }
}
