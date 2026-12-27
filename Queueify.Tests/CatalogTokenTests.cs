using System.Net;
using System.Text;
using Queueify.Models;
using Queueify.Services;

namespace Queueify.Tests;

/// <summary>
/// "Save and test" must test the keys the user just typed: a token fetched with the old secret
/// may not be reused after the secret changes.
/// </summary>
public class CatalogTokenTests
{
    /// <summary>Answers token requests with a fresh token and searches with an empty result.</summary>
    private sealed class FakeApi : HttpMessageHandler
    {
        public List<string> TokenAuthorizations { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            string body;
            if (url.Contains("token"))
            {
                TokenAuthorizations.Add(request.Headers.Authorization!.Parameter!);
                body = """{"access_token":"t","expires_in":3600}""";
            }
            else
            {
                body = url.Contains("spotify")
                    ? """{"albums":{"items":[]}}"""
                    : """{"data":{"relationships":{"albums":{"data":[]}}},"included":[]}""";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task Spotify_FetchesANewToken_WhenOnlyTheSecretChanged()
    {
        var api = new FakeApi();
        var settings = new AppSettings { SpotifyClientId = "id", SpotifyClientSecret = "old" };
        var catalog = new SpotifyCatalog(new HttpClient(api));

        await catalog.SearchAsync("x", settings, CancellationToken.None);
        settings.SpotifyClientSecret = "new";
        await catalog.SearchAsync("x", settings, CancellationToken.None);

        Assert.Equal(2, api.TokenAuthorizations.Count);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("id:new")), api.TokenAuthorizations[1]);
    }

    [Fact]
    public async Task Tidal_FetchesANewToken_WhenOnlyTheSecretChanged()
    {
        var api = new FakeApi();
        var settings = new AppSettings { TidalClientId = "id", TidalClientSecret = "old" };
        var catalog = new TidalCatalog(new HttpClient(api));

        await catalog.SearchAsync("x", settings, CancellationToken.None);
        settings.TidalClientSecret = "new";
        await catalog.SearchAsync("x", settings, CancellationToken.None);

        Assert.Equal(2, api.TokenAuthorizations.Count);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("id:new")), api.TokenAuthorizations[1]);
    }

    /// <summary>A token per client id; the first token request waits to be let go.</summary>
    private sealed class SlowFirstToken : HttpMessageHandler
    {
        public TaskCompletionSource Hold { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> SearchTokens { get; } = [];
        private int _tokenRequests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            string body;
            if (url.Contains("token"))
            {
                var id = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!)).Split(':')[0];
                if (Interlocked.Increment(ref _tokenRequests) == 1) await Hold.Task;
                body = $$"""{"access_token":"token-{{id}}","expires_in":3600}""";
            }
            else
            {
                lock (SearchTokens) SearchTokens.Add(request.Headers.Authorization!.Parameter!);
                body = url.Contains("spotify")
                    ? """{"albums":{"items":[]}}"""
                    : """{"data":{"relationships":{"albums":{"data":[]}}},"included":[]}""";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    [Theory]
    [InlineData(MusicService.Spotify)]
    [InlineData(MusicService.Tidal)]
    public async Task Overlapping_searches_with_different_keys_never_swap_tokens(MusicService service)
    {
        var api = new SlowFirstToken();
        var catalog = Catalogs.All(new HttpClient(api)).Single(c => c.Service == service);
        AppSettings Keys(string id) => new()
        {
            SpotifyClientId = id, SpotifyClientSecret = "s", TidalClientId = id, TidalClientSecret = "s",
        };
        var ct = TestContext.Current.CancellationToken;

        var a = catalog.SearchAsync("x", Keys("a"), ct);
        await catalog.SearchAsync("x", Keys("b"), ct);
        api.Hold.SetResult();
        await a;
        await catalog.SearchAsync("x", Keys("b"), ct);

        Assert.Equal(["token-b", "token-a", "token-b"], api.SearchTokens);
    }

    [Fact]
    public async Task Spotify_ReusesTheToken_WhileTheKeysStayTheSame()
    {
        var api = new FakeApi();
        var settings = new AppSettings { SpotifyClientId = "id", SpotifyClientSecret = "s" };
        var catalog = new SpotifyCatalog(new HttpClient(api));

        await catalog.SearchAsync("x", settings, CancellationToken.None);
        await catalog.SearchAsync("y", settings, CancellationToken.None);

        Assert.Single(api.TokenAuthorizations);
    }
}
