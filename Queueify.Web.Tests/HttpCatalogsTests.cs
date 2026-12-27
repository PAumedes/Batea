using System.Net;
using System.Text;
using Queueify.Models;
using Queueify.Web.Services;

namespace Queueify.Web.Tests;

public class HttpCatalogsTests
{
    /// <summary>Spotify with a token per client id and nothing to find; the first search waits to be let go.</summary>
    private sealed class Api : HttpMessageHandler, IHttpClientFactory
    {
        public TaskCompletionSource Hold { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<(string Query, string Token)> Searches { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body;
            if (request.RequestUri!.AbsolutePath.EndsWith("token", StringComparison.Ordinal))
            {
                var id = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!)).Split(':')[0];
                body = $$"""{"access_token":"token-{{id}}","expires_in":3600}""";
            }
            else
            {
                bool first;
                lock (Searches)
                {
                    first = Searches.Count == 0;
                    Searches.Add((request.RequestUri.Query, request.Headers.Authorization!.Parameter!));
                }
                if (first) await Hold.Task;
                body = """{"albums":{"items":[]}}""";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static AppSettings Keys(string id, string country) =>
        new() { SpotifyClientId = id, SpotifyClientSecret = "s", CountryCode = country };

    [Fact]
    public async Task A_search_keeps_its_own_settings_while_another_of_the_same_user_runs()
    {
        var api = new Api();
        var search = new AlbumSearch(new HttpCatalogs(api));
        var user = Guid.NewGuid().ToString("N");
        var ct = TestContext.Current.CancellationToken;

        var a = search.RunAsync("zed 1999", user, Keys("a", "AR"), ct); // nothing found, so the year is retried
        await search.RunAsync("other", user, Keys("b", "UY"), ct);
        api.Hold.SetResult();
        await a;

        var mine = api.Searches.Where(s => s.Query.Contains("q=zed", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, mine.Count);
        Assert.All(mine, s => Assert.Equal("token-a", s.Token));
        Assert.All(mine, s => Assert.Contains("market=AR", s.Query));
    }
}
