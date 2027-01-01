using PartyPulse.Models;

namespace PartyPulse
{
    public sealed class Configuration
    {
        public string ApiBaseUrl => "https://offline.invalid/";
    }
}

namespace PartyPulse.Authentication
{
    public sealed class AuthenticationManager
    {
        public Task<AccessTokenResult> EnsureAccessTokenAsync(VenueConnectionConfiguration venue,
            PlayerIdentity identity, string url, CancellationToken cancellationToken) =>
            Task.FromResult(AccessTokenResult.Succeeded(venue.ProfileId.ToString()));
    }
}

namespace PartyPulse.Api
{
    // Complete requests explicitly, including out-of-order polls. No HTTP client or sleeps.
    public sealed class PartyPulseApiClient
    {
        private sealed record Request(string Token, HttpMethod Method, string Path, object? Body, Action<object> Reply);
        private readonly List<Request> pending = [];

        public static bool TryCreateBaseUri(string url, out Uri? baseUri, out string error)
        {
            error = "";
            return Uri.TryCreate(url, UriKind.Absolute, out baseUri);
        }

        public Task<ApiResult<T>> SendAuthorizedAsync<T>(Uri baseUri, HttpMethod method, string path, string token,
            object? body, Func<T, bool> validate, CancellationToken cancellationToken)
        {
            var source = new TaskCompletionSource<ApiResult<T>>();
            pending.Add(new(token, method, path, body, response =>
            {
                if (response is not T value || !validate(value))
                    throw new InvalidOperationException($"Unexpected response for {path}");
                source.SetResult(ApiResult<T>.Succeeded(value));
            }));
            return source.Task;
        }

        public void Reply(VenueConnectionConfiguration venue, HttpMethod method, string route, object? body, object result)
        {
            var path = $"api/v1/dev/party-finder/{route}";
            var request = pending.SingleOrDefault(r => r.Token == venue.ProfileId.ToString() &&
                r.Method == method && r.Path == path && Equals(r.Body, body))
                ?? throw new InvalidOperationException($"Missing {method} {path} for {venue.DisplayLabel} with body {body}.");
            pending.Remove(request);
            request.Reply(result);
        }
    }
}

namespace PartyPulse.Services
{
    public sealed class PlayerIdentityProvider
    {
        public PlayerIdentity Identity { get; set; } = new("First", "World");
        public bool TryGetCurrent(out PlayerIdentity identity, out string reason)
        {
            identity = Identity;
            reason = "";
            return true;
        }
    }

    public sealed class VenueLocationProvider
    {
        public bool IsAtOpeningLocation(string world, string city, int ward, int plot, string type, string? outdoor,
            out string message)
        {
            message = "";
            return true;
        }
    }
}

namespace PartyPulse.OpeningPublications
{
    public sealed class OpeningPublicationManagementManager(params long[] openingIds)
    {
        public OpeningPublicationManagementSnapshot GetSnapshot(VenueConnectionConfiguration venue)
        {
            var now = DateTimeOffset.UtcNow;
            var openings = openingIds.Select(id => new OpeningPublicationOpeningSummary(
                id, now.AddMinutes(15), now.AddHours(2), null, null, "World", "City", 1, 2, "", [])).ToArray();
            return new(OpeningPublicationManagementStatus.Ready, "",
                new(new(false, false, false, true, true), now, [], openings, []), now, now);
        }
    }
}

namespace Dalamud.Plugin.Services
{
    public sealed class IPluginLog
    {
        public void Error(Exception error, string message) => throw new InvalidOperationException(message, error);
        public void Debug(string message, params object[] args) => throw new InvalidOperationException(message);
    }
}
