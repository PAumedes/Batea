using Queueify.Models;
using Queueify.Services;

namespace Queueify.Tests;

/// <summary>The search both apps run: every configured catalog at once, merged, with the year retry.</summary>
public class CatalogSearchTests
{
    private static AlbumMatch Match(MusicService service, string id, string title, string artist = "Soda Stereo", int year = 1986) =>
        new() { Service = service, Id = id, Title = title, Artists = [artist], Year = year };

    private sealed class Fake(MusicService service, params AlbumMatch[] answer) : ICatalog
    {
        public MusicService Service => service;
        public bool Configured { get; init; } = true;
        public bool IsConfigured(AppSettings settings) => Configured;
        public Func<string, CancellationToken, Task<List<AlbumMatch>>>? Answer { get; init; }
        public List<string> Asked { get; } = [];

        public Task<List<AlbumMatch>> SearchAsync(string q, AppSettings settings, CancellationToken ct)
        {
            Asked.Add(q);
            return Answer?.Invoke(q, ct) ?? Task.FromResult(answer.ToList());
        }

        public Func<string, Task<AlbumMatch?>>? ById { get; init; }
        public List<string> AskedIds { get; } = [];

        public Task<AlbumMatch?> AlbumAsync(string id, AppSettings settings, CancellationToken ct)
        {
            AskedIds.Add(id);
            return ById?.Invoke(id) ?? Task.FromResult<AlbumMatch?>(null);
        }
    }

    private static Fake Failing(MusicService service, Exception e) => new(service) { Answer = (_, _) => Task.FromException<List<AlbumMatch>>(e) };

    private static Task<CatalogSearchResult?> Run(string raw, params ICatalog[] catalogs) =>
        CatalogSearch.RunAsync(catalogs, new AppSettings(), raw, TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_same_album_on_both_services_is_one_confident_row()
    {
        var outcome = await Run("soda stereo signos",
            new Fake(MusicService.Spotify, Match(MusicService.Spotify, "sp1", "Signos")),
            new Fake(MusicService.Tidal, Match(MusicService.Tidal, "td1", "Signos")));

        var row = Assert.Single(outcome!.Results);
        Assert.Equal(("sp1", "td1"), (row.Spotify!.Id, row.Tidal!.Id));
        Assert.True(outcome.Confident);
        Assert.Empty(outcome.Errors);
    }

    [Fact]
    public async Task Catalogs_are_asked_at_the_same_time()
    {
        var spotifyAnswer = new TaskCompletionSource<List<AlbumMatch>>();
        var spotify = new Fake(MusicService.Spotify) { Answer = (_, _) => spotifyAnswer.Task };
        var tidal = new Fake(MusicService.Tidal);

        var running = Run("signos", spotify, tidal);

        Assert.Single(tidal.Asked); // while Spotify has not answered yet
        spotifyAnswer.SetResult([]);
        await running;
    }

    [Fact]
    public async Task An_unconfigured_service_is_not_asked()
    {
        var tidal = new Fake(MusicService.Tidal) { Configured = false };

        await Run("signos", new Fake(MusicService.Spotify, Match(MusicService.Spotify, "sp1", "Signos")), tidal);

        Assert.Empty(tidal.Asked);
    }

    [Fact]
    public async Task A_failing_service_is_reported_and_the_other_still_answers()
    {
        var outcome = await Run("soda stereo signos",
            Failing(MusicService.Spotify, new CatalogException("said no")),
            new Fake(MusicService.Tidal, Match(MusicService.Tidal, "td1", "Signos")));

        Assert.Single(outcome!.Results);
        Assert.Equal(["Spotify: said no"], outcome.Errors);
    }

    [Fact]
    public async Task Errors_are_in_the_catalogs_order_whichever_fails_first_and_said_once()
    {
        var late = new TaskCompletionSource<List<AlbumMatch>>();
        var running = Run("Prince 1999", // searched twice
            new Fake(MusicService.Spotify) { Answer = (_, _) => late.Task },
            Failing(MusicService.Tidal, new CatalogException("two")));
        late.SetException(new CatalogException("one"));

        Assert.Equal(["Spotify: one", "Tidal: two"], (await running)!.Errors);
    }

    [Fact]
    public async Task Timeouts_network_errors_and_surprises_are_readable()
    {
        foreach (var (thrown, key) in new (Exception, string)[]
        {
            (new TaskCanceledException("slow"), "search.timeout"),
            (new HttpRequestException("boom"), "search.network"),
            (new InvalidOperationException("odd"), "search.unexpected"),
        })
        {
            var outcome = await Run("signos", Failing(MusicService.Spotify, thrown));

            Assert.Equal([$"Spotify: {Loc.F(key, thrown.Message)}"], outcome!.Errors);
        }
    }

    [Fact]
    public async Task A_cancelled_search_returns_nothing()
    {
        using var cts = new CancellationTokenSource();
        var catalog = new Fake(MusicService.Spotify)
        {
            Answer = (_, ct) => { cts.Cancel(); return Task.FromCanceled<List<AlbumMatch>>(ct); },
        };

        Assert.Null(await CatalogSearch.RunAsync([catalog], new AppSettings(), "Prince 1999", cts.Token));
        Assert.Single(catalog.Asked);
    }

    [Fact]
    public async Task A_search_cancelled_during_the_year_retry_returns_nothing()
    {
        using var cts = new CancellationTokenSource();
        var catalog = new Fake(MusicService.Spotify)
        {
            Answer = (q, _) =>
            {
                if (q == "Prince 1999") cts.Cancel(); // the answer still arrives, too late
                return Task.FromResult<List<AlbumMatch>>([]);
            },
        };

        Assert.Null(await CatalogSearch.RunAsync([catalog], new AppSettings(), "Prince 1999", cts.Token));
        Assert.Equal(2, catalog.Asked.Count);
    }

    [Fact]
    public async Task A_number_that_may_be_the_title_is_searched_again_with_it()
    {
        var catalog = new Fake(MusicService.Spotify)
        {
            Answer = (q, _) => Task.FromResult<List<AlbumMatch>>(
                q == "Prince 1999" ? [Match(MusicService.Spotify, "sp9", "1999", "Prince", 1982)] : []),
        };

        var outcome = await Run("Prince 1999", catalog);

        Assert.Equal(["Prince", "Prince 1999"], catalog.Asked);
        Assert.Equal("sp9", outcome!.Results.Single().Spotify!.Id);
    }

    [Fact]
    public async Task The_same_id_from_one_service_counts_once()
    {
        // The second time round (the year retry) the catalog repeats itself, now under another title.
        var catalog = new Fake(MusicService.Spotify)
        {
            Answer = (q, _) => Task.FromResult<List<AlbumMatch>>([Match(MusicService.Spotify, "sp1", q == "Zed" ? "Alpha" : "Omega", "Nobody")]),
        };

        var outcome = await Run("Zed 1999", catalog);

        Assert.Equal("Alpha", Assert.Single(outcome!.Results).Title);
    }

    [Fact]
    public async Task Equal_scores_keep_the_first_services_rows_first_even_when_found_on_the_retry()
    {
        // Neither title says anything about what was typed, so both score the same.
        var outcome = await Run("Zed 1999",
            new Fake(MusicService.Spotify)
            {
                Answer = (q, _) => Task.FromResult<List<AlbumMatch>>(q == "Zed" ? [] : [Match(MusicService.Spotify, "sp", "Alpha", "Nobody")]),
            },
            new Fake(MusicService.Tidal, Match(MusicService.Tidal, "td", "Omega", "Nobody")));

        Assert.Equal(["Alpha", "Omega"], outcome!.Results.Select(r => r.Title));
    }

    [Fact]
    public void The_apps_catalogs_are_spotify_then_tidal_and_follow_the_keys()
    {
        using var http = new HttpClient();

        var catalogs = Catalogs.All(http);

        Assert.Equal([MusicService.Spotify, MusicService.Tidal], catalogs.Select(c => c.Service));
        var tidalKeys = new AppSettings { TidalClientId = "i", TidalClientSecret = "s" };
        Assert.Equal([false, true], catalogs.Select(c => c.IsConfigured(tidalKeys)));
        var spotifyKeys = new AppSettings { SpotifyClientId = "i", SpotifyClientSecret = "s" };
        Assert.Equal([true, false], catalogs.Select(c => c.IsConfigured(spotifyKeys)));
    }
}
