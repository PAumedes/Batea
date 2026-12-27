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

    private const string SpotifyId = "4aawyAB9vmqN3uQ7FjRGTy";
    private const string SpotifyLink = "https://open.spotify.com/album/" + SpotifyId + "?si=x";

    private static AlbumMatch Covered(MusicService service, string id, string title, string artist = "Soda Stereo") =>
        new() { Service = service, Id = id, Title = title, Artists = [artist], Year = 1986, CoverUrl = "https://covers/" + id };

    private static Fake Knowing(MusicService service, AlbumMatch? byId, params AlbumMatch[] search) =>
        new(service, search) { ById = _ => Task.FromResult(byId) };

    private static Task<CatalogSearchResult?> Paste(string text, params ICatalog[] catalogs) =>
        CatalogSearch.RunAsync(catalogs,
            new AppSettings { SpotifyClientId = "i", SpotifyClientSecret = "s", TidalClientId = "i", TidalClientSecret = "s" },
            text, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_pasted_link_finds_that_album_and_the_same_one_on_the_other_service()
    {
        // The pasted album is on Tidal, so the cover must not be Spotify's.
        var spotify = Knowing(MusicService.Spotify, null,
            Covered(MusicService.Spotify, "sp0", "Signos en vivo", "Somebody"), Covered(MusicService.Spotify, "sp1", "Signos"));
        var tidal = Knowing(MusicService.Tidal, Covered(MusicService.Tidal, "77", "Signos (Remastered 2007)"),
            Covered(MusicService.Tidal, "88", "Signos"));

        var outcome = (await Paste("escuchá https://tidal.com/album/77/u", spotify, tidal))!;

        Assert.Equal(["77"], tidal.AskedIds);
        Assert.Empty(spotify.AskedIds);
        Assert.Equal(["Soda Stereo Signos"], spotify.Asked);
        Assert.Equal(["Soda Stereo Signos"], tidal.Asked);
        var row = outcome.Results[0];
        Assert.Equal(("77", "sp1", "https://covers/77"), (row.Tidal!.Id, row.Spotify!.Id, row.CoverUrl));
        Assert.Equal(2, outcome.Results.Count);
        Assert.True(outcome.Confident);
        Assert.True(outcome.FromLink);
        Assert.Empty(outcome.Errors);
    }

    [Fact]
    public async Task A_number_in_a_pasted_albums_title_is_searched_with_it()
    {
        var spotify = Knowing(MusicService.Spotify, Covered(MusicService.Spotify, SpotifyId, "1989", "Taylor Swift"));

        await Paste(SpotifyLink, spotify);

        Assert.Equal(["Taylor Swift 1989"], spotify.Asked);
    }

    [Fact]
    public async Task The_pasted_album_shows_even_when_the_search_after_it_fails()
    {
        var spotify = Knowing(MusicService.Spotify, Covered(MusicService.Spotify, SpotifyId, "Signos"));

        var outcome = (await Paste(SpotifyLink, spotify, Failing(MusicService.Tidal, new CatalogException("down"))))!;

        Assert.Equal(SpotifyId, Assert.Single(outcome.Results).Spotify!.Id);
        Assert.True(outcome.Confident);
        Assert.Equal(["Tidal: down"], outcome.Errors);
    }

    [Fact]
    public async Task A_pasted_album_without_artists_takes_in_nobody_elses_album_of_that_name()
    {
        var pasted = new AlbumMatch { Service = MusicService.Spotify, Id = SpotifyId, Title = "Signos", Artists = [] };
        var spotify = Knowing(MusicService.Spotify, pasted, pasted);
        var tidal = Knowing(MusicService.Tidal, null, Covered(MusicService.Tidal, "td1", "Signos", "Somebody Else"));

        var outcome = (await Paste(SpotifyLink, spotify, tidal))!;

        Assert.Equal(2, outcome.Results.Count);
        Assert.Null(outcome.Results[0].Tidal);
        Assert.Equal(SpotifyId, outcome.Results[0].Spotify!.Id);
    }

    [Theory]
    [InlineData(SpotifyLink, "link.not_found")]
    [InlineData("https://open.spotify.com/track/" + SpotifyId, "link.not_album")]
    [InlineData("https://spotify.link/abc", "link.short")]
    public async Task A_link_that_leads_to_no_album_says_why_and_is_never_searched(string text, string key)
    {
        var spotify = Knowing(MusicService.Spotify, null);
        var tidal = Knowing(MusicService.Tidal, null);

        var outcome = (await Paste(text, spotify, tidal))!;

        Assert.Equal([Loc.F(key, "Spotify")], outcome.Errors);
        Assert.Empty(outcome.Results);
        Assert.False(outcome.Confident);
        Assert.True(outcome.FromLink);
        Assert.Empty(spotify.Asked.Concat(tidal.Asked));
    }

    [Fact]
    public async Task A_link_to_a_service_without_keys_asks_nobody()
    {
        var spotify = new Fake(MusicService.Spotify) { Configured = false };
        var tidal = new Fake(MusicService.Tidal);

        var outcome = (await Run(SpotifyLink, spotify, tidal))!;

        Assert.Equal([Loc.F("link.no_keys", "Spotify")], outcome.Errors);
        Assert.Empty(spotify.AskedIds);
        Assert.Empty(spotify.Asked.Concat(tidal.Asked));
    }

    [Fact]
    public async Task A_failed_request_for_the_album_is_reported_and_nothing_else_is_asked()
    {
        var spotify = new Fake(MusicService.Spotify) { ById = _ => Task.FromException<AlbumMatch?>(new CatalogException("busy")) };

        var outcome = (await Paste(SpotifyLink, spotify))!;

        Assert.Equal(["Spotify: busy"], outcome.Errors);
        Assert.Empty(outcome.Results);
        Assert.Empty(spotify.Asked);
    }

    [Fact]
    public async Task A_search_cancelled_while_reading_the_link_returns_nothing()
    {
        using var cts = new CancellationTokenSource();
        var spotify = new Fake(MusicService.Spotify)
        {
            ById = _ => { cts.Cancel(); return Task.FromCanceled<AlbumMatch?>(cts.Token); },
        };

        Assert.Null(await CatalogSearch.RunAsync([spotify],
            new AppSettings { SpotifyClientId = "i", SpotifyClientSecret = "s" }, SpotifyLink, cts.Token));
    }

    [Fact]
    public async Task Text_that_is_no_link_is_searched_up_to_500_characters()
    {
        var catalog = new Fake(MusicService.Spotify);

        await Run(new string('a', 2000), catalog);

        Assert.Equal([new string('a', 500)], catalog.Asked);
    }

    [Fact]
    public async Task A_link_far_into_a_long_message_keeps_its_whole_id()
    {
        var tidal = Knowing(MusicService.Tidal, null);

        await Paste(new string('a', 1900) + " https://tidal.com/album/77646169", tidal);

        Assert.Equal(["77646169"], tidal.AskedIds);
    }

    [Fact]
    public async Task A_search_that_only_failed_can_be_asked_again()
    {
        var down = Failing(MusicService.Spotify, new CatalogException("down"));

        Assert.True((await Run("signos", down))!.Failed);
        Assert.False((await Run("signos", down, new Fake(MusicService.Tidal, Match(MusicService.Tidal, "td", "Signos"))))!.Failed);
        Assert.False((await Run("signos", new Fake(MusicService.Spotify)))!.Failed);   // nothing found is an answer
    }

    [Fact]
    public void The_line_under_the_search_box_follows_what_was_found()
    {
        var row = Matcher.Combine([Match(MusicService.Spotify, "a", "Signos")], "signos");

        Assert.Equal(Loc.T("search.none"), CatalogSearch.Status([], false, fromLink: false));
        Assert.Equal("", CatalogSearch.Status([], false, fromLink: true));   // the error says it all
        Assert.Equal(Loc.T("search.press_enter"), CatalogSearch.Status(row, true, false));
        Assert.Equal(Loc.T("search.no_close"), CatalogSearch.Status(row, false, false));
        row[0].QueueState = "saved";
        Assert.Equal(Loc.T("search.already"), CatalogSearch.Status(row, true, true));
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
