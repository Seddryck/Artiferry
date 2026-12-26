using System.Net;
using OrasProject.Oras.Registry.Remote.Auth;

namespace Artiferry.Core;

/// <summary>OCI authentication settings with credentials scoped to the registry origin.</summary>
public sealed class OciRegistryClient
{
    private static readonly HttpClient Transport = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
    });

    private readonly HttpClient transport;
    private readonly ICredentialProvider? credentials;
    private readonly IAccessTokenProvider? accessTokens;
    private readonly string? clientId;
    private readonly bool forceOAuth;

    public OciRegistryClient(ICredentialProvider? credentials = null, IAccessTokenProvider? accessTokens = null)
        : this(Transport, credentials, accessTokens)
    {
    }

    internal OciRegistryClient(HttpClient transport, ICredentialProvider? credentials = null, IAccessTokenProvider? accessTokens = null)
    {
        this.transport = transport;
        this.credentials = credentials;
        this.accessTokens = accessTokens;
    }

    private OciRegistryClient(Client client)
        : this(Transport, client.CredentialProvider, client.AccessTokenProvider)
    {
        clientId = client.ClientId;
        forceOAuth = client.ForceAttemptOAuth2;
    }

    internal static OciRegistryClient FromOras(IClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (client.GetType() != typeof(Client))
            throw new ArgumentException("Use OciRegistryClient to configure OCI credentials and transport policy.", nameof(client));

        return new((Client)client);
    }

    internal IClient Bind(string repository)
    {
        var origin = new Uri("https://" + repository);
        var auth = new Client(transport, transport, credentials, accessTokens, cache: null)
        {
            RealmValidator = new SameOriginRealm(origin),
            ClientId = clientId,
            ForceAttemptOAuth2 = forceOAuth,
        };
        return new OriginClient(origin, auth, transport);
    }

    private static bool IsHttps(Uri uri)
        => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0;

    private static bool IsOrigin(Uri uri, Uri origin)
        => IsHttps(uri) && uri.Port == origin.Port
            && string.Equals(uri.IdnHost, origin.IdnHost, StringComparison.OrdinalIgnoreCase);

    private sealed class SameOriginRealm(Uri origin) : IRealmValidator
    {
        public Task<bool> IsRealmAllowedAsync(Uri registryUri, Uri realmUri, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(IsOrigin(registryUri, origin) && IsOrigin(realmUri, origin));
        }
    }

    private sealed class OriginClient(Uri origin, Client auth, HttpClient transport) : IClient
    {
        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage originalRequest, string? partitionId = null,
            bool allowAutoRedirect = true, CancellationToken cancellationToken = default)
        {
            var current = originalRequest.RequestUri;
            if (current is null || !IsOrigin(current, origin))
                throw new HttpRequestException("The OCI request is outside the configured registry origin.");

            var response = await auth.SendAsync(originalRequest, partitionId, false, cancellationToken).ConfigureAwait(false);
            if (!allowAutoRedirect || (originalRequest.Method != HttpMethod.Get && originalRequest.Method != HttpMethod.Head))
                return response;

            var anonymous = false;
            for (var hop = 0; IsRedirect(response.StatusCode); hop++)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (hop >= 10 || location is null || !Uri.TryCreate(current, location, out var target) || !IsHttps(target))
                    throw new HttpRequestException("The OCI registry returned an invalid redirect.");

                anonymous |= !IsOrigin(target, origin);
                using var redirected = new HttpRequestMessage(originalRequest.Method, target);
                foreach (var value in originalRequest.Headers.Accept)
                    redirected.Headers.Accept.Add(value);

                response = anonymous
                    ? await transport.SendAsync(redirected, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false)
                    : await auth.SendAsync(redirected, partitionId, false, cancellationToken).ConfigureAwait(false);
                current = target;
            }

            return response;
        }

        private static bool IsRedirect(HttpStatusCode status)
            => status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
    }
}
