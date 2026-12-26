using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using OrasProject.Oras.Registry.Remote.Auth;

namespace Artiferry.Core.Testing;

public class OciRegistryClientTest
{
    private static readonly ICredentialProvider Credentials = new SingleRegistryCredentialProvider(
        "registry.example", new Credential("registry-user", "test-password", null, null));

    [TestCase("https://auth.example/token")]
    [TestCase("https://registry.example:444/token")]
    [TestCase("http://registry.example/token")]
    public void Send_BearerChallengeOutsideOrigin_DoesNotContactRealm(string realm)
    {
        var requests = new List<Uri>();
        using var transport = new HttpClient(new StubHttpHandler((request, _) =>
        {
            requests.Add(request.RequestUri!);
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer", $"realm=\"{realm}\""));
            return Task.FromResult(response);
        }));
        var client = new OciRegistryClient(transport, Credentials).Bind("registry.example/artifacts/test");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://registry.example/v2/artifacts/test/blobs/example");

        Assert.ThrowsAsync<AuthenticationException>(async () => await client.SendAsync(request));
        Assert.That(requests, Is.EqualTo(new[] { request.RequestUri }));
    }

    [TestCase("https://cdn.example/archive.zip", null)]
    [TestCase("https://registry.example:444/archive.zip", null)]
    [TestCase("https://registry.example:443/archive.zip", "Basic")]
    public async Task Send_FollowsHttpsRedirectWithCredentialsOnlyAtRegistryOrigin(string location, string? redirectedScheme)
    {
        var authenticatedRegistryRequest = false;
        var redirected = false;
        using var transport = new HttpClient(new StubHttpHandler((request, _) =>
        {
            HttpResponseMessage response;
            if (request.RequestUri!.AbsolutePath == "/archive.zip")
            {
                redirected = true;
                Assert.That(request.Headers.Authorization?.Scheme, Is.EqualTo(redirectedScheme).Or.Null);
                if (redirectedScheme is not null && request.Headers.Authorization is null)
                    return Task.FromResult(BasicChallenge());

                response = new HttpResponseMessage(HttpStatusCode.OK);
            }
            else if (request.Headers.Authorization?.Scheme == "Basic")
            {
                authenticatedRegistryRequest = true;
                response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                response.Headers.Location = new Uri(location);
            }
            else
            {
                response = BasicChallenge();
            }

            return Task.FromResult(response);
        }));
        var client = new OciRegistryClient(transport, Credentials).Bind("registry.example/artifacts/test");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://registry.example/v2/artifacts/test/blobs/example");

        using var result = await client.SendAsync(request);

        Assert.That(result.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(authenticatedRegistryRequest, Is.True);
        Assert.That(redirected, Is.True);
    }

    private static HttpResponseMessage BasicChallenge()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Basic", "realm=\"registry\""));
        return response;
    }
}
