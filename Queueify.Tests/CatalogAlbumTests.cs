using System.Net;
using System.Text;
using Queueify.Models;
using Queueify.Services;

namespace Queueify.Tests;

/// <summary>One album asked for by its id, as a pasted link does.</summary>
public class CatalogAlbumTests
{
    private const string SpotifyId = "4aawyAB9vmqN3uQ7FjRGTy";

    private sealed class FakeApi(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            bool token = request.RequestUri!.ToString().Contains("token");
            if (!token) Asked.Add(request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(token ? HttpStatusCode.OK : status)
            {
                Content = new StringContent(token ? """{"access_token":"t","expires_in":3600}""" : body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static Task<AlbumMatch?> Spotify(FakeApi api, string id = SpotifyId) =>
        new SpotifyCatalog(new HttpClient(api)).AlbumAsync(id,
            new AppSettings { SpotifyClientId = "i", SpotifyClientSecret = "s", CountryCode = "AR" }, CancellationToken.None);

    private static Task<AlbumMatch?> Tidal(FakeApi api, string id = "1234") =>
        new TidalCatalog(new HttpClient(api)).AlbumAsync(id,
            new AppSettings { TidalClientId = "i", TidalClientSecret = "s", CountryCode = "AR" }, CancellationToken.None);

    private const string SpotifyAlbum = """
        {"id":"another","name":"Signos","artists":[{"name":"Soda Stereo"}],"release_date":"1986-11-10","album_type":"album",
         "images":[{"url":"https://i/640","width":640},{"url":"https://i/300","width":300}]}
        """;

    private const string TidalAlbum = """
        {"data":[{"id":"1234","type":"albums","attributes":{"title":"Signos","version":"Remaster","releaseDate":"1986-11-10","albumType":"ALBUM"},
          "relationships":{"artists":{"data":[{"id":"a1","type":"artists"}]},"coverArt":{"data":[{"id":"c1","type":"artworks"}]}}}],
         "included":[{"id":"a1","type":"artists","attributes":{"name":"Soda Stereo"}},
          {"id":"c1","type":"artworks","attributes":{"files":[{"href":"https://t/320","meta":{"width":320}}]}}]}
        """;

    [Fact]
    public async Task Spotify_reads_the_album_and_keeps_the_id_asked_for()
    {
        var api = new FakeApi(HttpStatusCode.OK, SpotifyAlbum);

        var album = (await Spotify(api))!;

        Assert.Equal($"https://api.spotify.com/v1/albums/{SpotifyId}?market=AR", Assert.Single(api.Asked).AbsoluteUri);
        Assert.Equal((SpotifyId, "Signos", "Soda Stereo", (int?)1986, "https://i/300"), (album.Id, album.Title, album.Artist, album.Year, album.CoverUrl));
    }

    [Fact]
    public async Task Tidal_reads_the_album_with_the_request_the_search_makes()
    {
        var api = new FakeApi(HttpStatusCode.OK, TidalAlbum);

        var album = (await Tidal(api))!;

        Assert.Equal("https://openapi.tidal.com/v2/albums?countryCode=AR&include=artists,coverArt&filter%5Bid%5D=1234", Assert.Single(api.Asked).AbsoluteUri);
        Assert.Equal(("1234", "Signos (Remaster)", "Soda Stereo", (int?)1986, "https://t/320"), (album.Id, album.Title, album.Artist, album.Year, album.CoverUrl));
    }

    [Fact]
    public async Task An_album_the_service_does_not_have_is_null()
    {
        Assert.Null(await Spotify(new FakeApi(HttpStatusCode.NotFound, "{}")));
        Assert.Null(await Spotify(new FakeApi(HttpStatusCode.BadRequest, """{"error":{"status":400,"message":"Invalid base62 id"}}""")));
        Assert.Null(await Spotify(new FakeApi(HttpStatusCode.OK, """{"name":"","artists":[]}""")));   // taken down
        Assert.Null(await Tidal(new FakeApi(HttpStatusCode.NotFound, "{}")));
        Assert.Null(await Tidal(new FakeApi(HttpStatusCode.OK, """{"data":[]}""")));
        Assert.Null(await Tidal(new FakeApi(HttpStatusCode.OK, TidalAlbum), "999"));   // some other album
    }

    [Fact]
    public async Task A_search_answered_not_found_is_still_an_error()
    {
        var ex = await Assert.ThrowsAsync<CatalogException>(() => new TidalCatalog(new HttpClient(new FakeApi(HttpStatusCode.NotFound, "nope")))
            .SearchAsync("x", new AppSettings { TidalClientId = "i", TidalClientSecret = "s" }, CancellationToken.None));

        Assert.Equal(Loc.F("catalog.error", "Tidal", 404, "nope"), ex.Message);
    }

    // Spotify can answer for an album the country can't play.
    [Theory]
    [InlineData("""{"name":"x","artists":[],"restrictions":{"reason":"market"}}""", false)]
    [InlineData("""{"name":"x","artists":[],"tracks":{"items":[{"is_playable":false},{"is_playable":false}]}}""", false)]
    [InlineData("""{"name":"x","artists":[],"tracks":{"items":[{"is_playable":false},{"is_playable":true}]}}""", true)]
    [InlineData("""{"name":"x","artists":[],"tracks":{"items":[{}]}}""", true)]
    [InlineData("""{"name":"x","artists":[],"tracks":{"items":[]},"restrictions":{"reason":"explicit"}}""", true)]
    public async Task The_country_decides_whether_Spotify_has_the_album(string body, bool there) =>
        Assert.Equal(there, await Spotify(new FakeApi(HttpStatusCode.OK, body)) != null);

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "tidal.refused")]
    [InlineData(HttpStatusCode.TooManyRequests, "catalog.rate_limited")]
    public async Task Refusals_and_rate_limits_say_so(HttpStatusCode status, string tidalKey)
    {
        var tidal = await Assert.ThrowsAsync<CatalogException>(() => Tidal(new FakeApi(status, "{}")));
        var spotify = await Assert.ThrowsAsync<CatalogException>(() => Spotify(new FakeApi(status, "{}")));

        Assert.Equal(Loc.F(tidalKey, "Tidal"), tidal.Message);
        Assert.Equal(status == HttpStatusCode.TooManyRequests ? Loc.F("catalog.rate_limited", "Spotify") : Loc.F("catalog.error", "Spotify", 401, "{}"), spotify.Message);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("[]")]
    [InlineData("""{"name":5,"artists":[]}""")]
    [InlineData("""{"name":"x","artists":"none"}""")]
    public async Task A_bad_Spotify_answer_is_a_catalog_error(string body) =>
        await Assert.ThrowsAsync<CatalogException>(() => Spotify(new FakeApi(HttpStatusCode.OK, body)));

    [Theory]
    [InlineData("<html>")]
    [InlineData("{}")]
    [InlineData("""{"data":{}}""")]
    [InlineData("""{"data":[{"id":"1234"}]}""")]
    [InlineData("""{"data":[{"id":"1234","attributes":{"title":5}}]}""")]
    public async Task A_bad_Tidal_answer_is_a_catalog_error(string body) =>
        await Assert.ThrowsAsync<CatalogException>(() => Tidal(new FakeApi(HttpStatusCode.OK, body)));
}
