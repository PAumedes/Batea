using Microsoft.Data.Sqlite;
using Queueify.Models;
using Queueify.Services;

namespace Queueify.Tests;

public sealed class AlbumEditTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "queueify-tests", Guid.NewGuid().ToString("N"));
    private readonly BacklogStore _store;

    public AlbumEditTests() => _store = new BacklogStore(Path.Combine(_dir, "queueify.db"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private BacklogItem Saved(string artist = "Charly Garcia", string album = "Clics Modernos", string? tidal = "1", string? spotify = null)
    {
        var item = new BacklogItem
        {
            Artist = artist, Album = album, Year = 1983, Source = "Pelo", CoverUrl = tidal == null ? null : "https://c/1.jpg",
            TidalId = tidal, SpotifyId = spotify, AddedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local),
            ListenedAt = new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Local), Rating = 4,
        };
        _store.Insert(item);
        _store.MarkUploaded(item);
        return _store.FindByUid(item.Uid)!;
    }

    private BacklogItem Now(BacklogItem item) => _store.FindByUid(item.Uid)!;

    private static AlbumResult Found(string title, string artist, int? year, string? spotify = null, string? tidal = null)
    {
        AlbumMatch Match(MusicService service, string id) => new()
        {
            Service = service, Id = id, Title = title, Artists = [artist], Year = year, CoverUrl = $"https://c/{id}.jpg",
        };
        var result = new AlbumResult(Match(spotify != null ? MusicService.Spotify : MusicService.Tidal, spotify ?? tidal!), title.ToLowerInvariant(), artist.ToLowerInvariant());
        if (spotify != null && tidal != null) result.Absorb(Match(MusicService.Tidal, tidal));
        return result;
    }

    [Fact]
    public void TheFields_AreTheStoredAlbums()
    {
        var fields = AlbumFields.Of(Saved(spotify: "s1"));

        Assert.Equal(new AlbumFields("Charly Garcia", "Clics Modernos", "1983", "Pelo", new AlbumLinks("https://c/1.jpg", "s1", "1")), fields);
        Assert.Equal("Charly Garcia Clics Modernos", fields.Query);
    }

    [Fact]
    public void Save_WritesTheChangedFields_AndKeepsUidDatesAndRating()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);

        var result = AlbumEdit.Save(_store, item.Uid, opened, opened with { Artist = " Charly García ", Year = "1984" });

        Assert.Equal(EditOutcome.Saved, result.Outcome);
        var now = Now(item);
        Assert.Equal(("Charly García", 1984, "Clics Modernos", "Pelo"), (now.Artist, now.Year, now.Album, now.Source));
        Assert.Equal((item.Uid, item.AddedAt, item.ListenedAt, 4.0), (now.Uid, now.AddedAt, now.ListenedAt, now.Rating));
        Assert.Equal(("1", "https://c/1.jpg"), (now.TidalId, now.CoverUrl));
        Assert.True(now.Dirty);
        Assert.True(now.UpdatedAt > item.UpdatedAt);
    }

    [Fact]
    public void Save_KeepsWhatASyncChangedWhileTheAlbumWasBeingEdited()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);
        var elsewhere = Now(item);
        (elsewhere.Source, elsewhere.Rating, elsewhere.SpotifyId) = ("Rolling Stone", 2, "s9");
        _store.Update(elsewhere);

        AlbumEdit.Save(_store, item.Uid, opened, opened with { Year = "1984" });

        var now = Now(item);
        Assert.Equal((1984, "Rolling Stone", 2.0, "s9"), (now.Year, now.Source, now.Rating, now.SpotifyId));
    }

    [Fact]
    public void Save_OfADeletedAlbum_StoresNothing()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);
        _store.Delete(Now(item));

        var result = AlbumEdit.Save(_store, item.Uid, opened, opened with { Year = "1984" });

        Assert.Equal(EditOutcome.Deleted, result.Outcome);
        Assert.Empty(_store.LoadAll());
        Assert.Equal(1983, Now(item).Year);
    }

    [Fact]
    public void Save_OfAnAlbumAlreadyGoneForGood_StoresNothing()
    {
        var opened = AlbumFields.Of(Saved());

        Assert.Equal(EditOutcome.Deleted, AlbumEdit.Save(_store, "gone", opened, opened with { Year = "1984" }).Outcome);
    }

    [Fact]
    public void Save_WithNoChanges_WritesNothing()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);

        var result = AlbumEdit.Save(_store, item.Uid, opened, opened with { Artist = "Charly Garcia ", Year = " 1983", Magazine = "Pelo " });

        Assert.Equal(EditOutcome.Unchanged, result.Outcome);
        Assert.False(Now(item).Dirty);
        Assert.Equal(item.UpdatedAt, Now(item).UpdatedAt);
    }

    [Fact]
    public void Save_OfWhatASyncAlreadyBrought_WritesNothing()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);
        var elsewhere = Now(item);
        elsewhere.Year = 1984;
        _store.Update(elsewhere);

        var result = AlbumEdit.Save(_store, item.Uid, opened, opened with { Year = "1984" });

        Assert.Equal(EditOutcome.Unchanged, result.Outcome);
        Assert.Equal(elsewhere.UpdatedAt, Now(item).UpdatedAt);
    }

    [Fact]
    public void Save_EmptiedFields_AreStoredAsNone()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);

        AlbumEdit.Save(_store, item.Uid, opened, opened with { Artist = "  ", Year = "", Magazine = " " });

        var now = Now(item);
        Assert.Equal("", now.Artist);
        Assert.Null(now.Year);
        Assert.Null(now.Source);
    }

    [Fact]
    public void Choosing_AResult_FillsTheAlbumCoverAndBothIds()
    {
        var item = Saved(tidal: "1");

        var filled = AlbumFields.Of(item).Choosing(Found("Piano Bar", "Charly García", 1984, spotify: "s2"));

        // Both ids come from the row: the service it isn't on loses the wrong match's id.
        Assert.Equal(new AlbumFields("Charly García", "Piano Bar", "1984", "Pelo", new AlbumLinks("https://c/s2.jpg", "s2", null)) { Chosen = true }, filled);
    }

    [Fact]
    public void Choosing_AResultWithoutAYear_EmptiesTheYear()
    {
        Assert.Equal("", AlbumFields.Of(Saved()).Choosing(Found("Piano Bar", "Charly", null, tidal: "2")).Year);
    }

    [Fact]
    public void Save_ANewLink_ReplacesTheWholeLink_EvenOverASyncedOne()
    {
        var item = Saved(tidal: "1");
        var opened = AlbumFields.Of(item);
        var elsewhere = Now(item);
        elsewhere.SpotifyId = "wrong";
        _store.Update(elsewhere);

        AlbumEdit.Save(_store, item.Uid, opened, opened.Choosing(Found("Piano Bar", "Charly García", 1984, tidal: "2")));

        var now = Now(item);
        Assert.Equal(("Piano Bar", "2", null, "https://c/2.jpg"), (now.Album, now.TidalId, now.SpotifyId, now.CoverUrl));
    }

    [Fact]
    public void Save_ANewLink_WritesTheWholeRecord_AndLeavesTheSyncedMagazine()
    {
        var item = Saved("Charly Garcia", "Clics Modernos", tidal: "1");
        var opened = AlbumFields.Of(item);
        var elsewhere = Now(item);
        (elsewhere.Artist, elsewhere.Album, elsewhere.Year, elsewhere.Source) = ("Soda Stereo", "Signos", 1986, "Rock");
        _store.Update(elsewhere);

        // Same artist and year as the dialog opened with: they are still part of the chosen record.
        AlbumEdit.Save(_store, item.Uid, opened, opened.Choosing(Found("Piano Bar", "Charly Garcia", 1983, tidal: "2")));

        var now = Now(item);
        Assert.Equal(("Charly Garcia", "Piano Bar", 1983, "2", "Rock"), (now.Artist, now.Album, now.Year, now.TidalId, now.Source));
    }

    [Fact]
    public void Undo_OfANewLink_PutsBackNothingOfTheRecord_OnceItChangedAgain()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);
        var saved = AlbumEdit.Save(_store, item.Uid, opened,
            opened.Choosing(Found("Piano Bar", "Charly García", 1984, tidal: "2")) with { Magazine = "Rock" });
        var elsewhere = Now(item);
        elsewhere.Year = 1999;
        _store.Update(elsewhere);

        AlbumEdit.Undo(_store, saved);

        var now = Now(item);
        Assert.Equal(("Charly García", "Piano Bar", 1999, "2", "https://c/2.jpg"), (now.Artist, now.Album, now.Year, now.TidalId, now.CoverUrl));
        Assert.Equal("Pelo", now.Source);
    }

    [Fact]
    public void Undo_OfANewLink_DoesNotBringBackAnAlbumSavedByNameMeanwhile()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);
        var saved = AlbumEdit.Save(_store, item.Uid, opened, opened.Choosing(Found("Piano Bar", "Charly García", 1984, tidal: "2")));
        Saved("Charly Garcia", "Clics Modernos", tidal: "77");

        AlbumEdit.Undo(_store, saved);

        Assert.Equal(("Piano Bar", "2"), (Now(item).Album, Now(item).TidalId));
    }

    [Fact]
    public void Choosing_AResultWithAnUnbelievableYear_EmptiesTheYear()
    {
        Assert.Equal("", AlbumFields.Of(Saved()).Choosing(Found("Piano Bar", "Charly", 0, tidal: "2")).Year);
    }

    [Fact]
    public void Save_ClearsAStoredYearThatWasNeverValid()
    {
        var item = Saved();
        item.Year = 1;
        _store.Update(item);
        var opened = AlbumFields.Of(Now(item));

        var result = AlbumEdit.Save(_store, item.Uid, opened, opened with { Year = "" });

        Assert.Equal(EditOutcome.Saved, result.Outcome);
        Assert.Null(Now(item).Year);
    }

    [Theory]
    [InlineData("Clics", "19", false, false)]
    [InlineData("Clics", "19", true, true)]
    [InlineData("Clics", "0999", false, true)]
    [InlineData("", "19", false, true)]
    public void AHalfTypedYear_IsNotComplainedAboutYet(string album, string year, bool left, bool shown)
    {
        var fields = new AlbumFields("", album, year, "", default);

        Assert.Equal(shown, fields.ProblemToShow(left) != null);
    }

    [Fact]
    public void APastedLinksAlbum_IsTheOneToChooseAtOnce()
    {
        var other = Found("Signos", "Soda", 1986, tidal: "3");
        var match = new AlbumMatch { Service = MusicService.Tidal, Id = "2", Title = "Piano Bar", Artists = ["Charly"] };
        var pasted = new AlbumResult(match, "piano bar", "charly") { Pasted = match };

        var fields = new AlbumFields("", "", "", "", default);
        Assert.Same(pasted, AlbumEdit.Linked([pasted, other], fields, fields));
        Assert.Null(AlbumEdit.Linked([other], fields, fields));
    }

    [Fact]
    public void RemovingTheLink_ClearsTheIdsAndTheCover()
    {
        var item = Saved(spotify: "s1");
        var opened = AlbumFields.Of(item);

        AlbumEdit.Save(_store, item.Uid, opened, opened with { Links = default });

        var now = Now(item);
        Assert.False(now.CanPlay);
        Assert.Null(now.CoverUrl);
        Assert.Equal("Clics Modernos", now.Album);
    }

    [Theory]
    [InlineData("s2", null)]
    [InlineData(null, "2")]
    public void Save_NeverLetsTwoAlbumsHoldTheSameLink(string? spotify, string? tidal)
    {
        var other = Saved("Charly", "Yendo de la cama al living", tidal: "2", spotify: "s2");
        var item = Saved();
        var opened = AlbumFields.Of(item);

        var result = AlbumEdit.Save(_store, item.Uid, opened, opened with { Links = new AlbumLinks(null, spotify, tidal) });

        Assert.Equal(EditOutcome.Duplicate, result.Outcome);
        Assert.Equal(other.Uid, result.Other!.Uid);
        Assert.Equal("1", Now(item).TidalId);
        Assert.False(Now(item).Dirty);
    }

    [Fact]
    public void Save_NeverLinksToAnAlbumSavedByName()
    {
        Saved("Charly García", "Piano Bar", tidal: null);
        var item = Saved();
        var opened = AlbumFields.Of(item);

        var result = AlbumEdit.Save(_store, item.Uid, opened, opened.Choosing(Found("Piano Bar", "Charly García", 1984, tidal: "7")));

        Assert.Equal(EditOutcome.Duplicate, result.Outcome);
    }

    [Fact]
    public void Save_OfAnAlbumThatWasAlreadyTwice_CanStillFixItsText()
    {
        Saved();
        var item = Saved();
        var opened = AlbumFields.Of(item);

        Assert.Equal(EditOutcome.Saved, AlbumEdit.Save(_store, item.Uid, opened, opened with { Year = "1984" }).Outcome);
    }

    [Fact]
    public void Results_ShowWhichAreSavedAsAnotherAlbum_NotAsThisOne()
    {
        var item = Saved(tidal: "1");
        var other = Saved("Charly", "Piano Bar", tidal: "2");
        AlbumResult[] results = [Found("Clics Modernos", "Charly Garcia", 1983, tidal: "1"), Found("Piano Bar", "Charly", 1984, tidal: "2")];

        AlbumEdit.Mark(results, [item, other], item.Uid);

        Assert.Null(results[0].QueueState);
        Assert.Equal(Loc.T("search.state.listened"), results[1].QueueState);
    }

    [Theory]
    [InlineData("Clics", "", true)]
    [InlineData("Clics", " 1000 ", true)]
    [InlineData("Clics", "3000", true)]
    [InlineData("  ", "1983", false)]
    [InlineData("Clics", "999", false)]
    [InlineData("Clics", "3001", false)]
    [InlineData("Clics", "83s", false)]
    [InlineData("Clics", "-1983", false)]
    public void TheAlbumNameIsRequired_AndTheYearIsEmptyOrBelievable(string album, string year, bool valid)
    {
        var fields = new AlbumFields("", album, year, "", default);

        Assert.Equal(valid, fields.Problem == null);
    }

    [Fact]
    public void Save_OfSomethingInvalid_StoresNothing()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);

        Assert.Throws<ArgumentException>(() => AlbumEdit.Save(_store, item.Uid, opened, opened with { Album = "" }));
        Assert.Equal("Clics Modernos", Now(item).Album);
    }

    [Fact]
    public void Save_CutsTextWhereAddingDoes()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);
        var longText = new string('a', 600);

        AlbumEdit.Save(_store, item.Uid, opened, opened with { Artist = longText, Album = longText, Magazine = longText });

        var now = Now(item);
        Assert.Equal((500, 500, 500), (now.Artist.Length, now.Album.Length, now.Source!.Length));
    }

    [Fact]
    public void Undo_PutsBackWhatWasChanged_AsANewChange()
    {
        var item = Saved(spotify: "s1");
        var opened = AlbumFields.Of(item);
        var saved = AlbumEdit.Save(_store, item.Uid, opened, opened with { Year = "1984", Magazine = "", Links = default });
        _store.MarkUploaded(Now(item));

        AlbumEdit.Undo(_store, saved);

        var now = Now(item);
        Assert.Equal(AlbumFields.Of(item), AlbumFields.Of(now));
        Assert.True(now.Dirty);
    }

    [Fact]
    public void Undo_NeverOverwritesNewerData()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);
        var saved = AlbumEdit.Save(_store, item.Uid, opened, opened with { Year = "1984", Magazine = "Rock" });
        var elsewhere = Now(item);
        (elsewhere.Year, elsewhere.Rating) = (1999, 1);
        _store.Update(elsewhere);

        AlbumEdit.Undo(_store, saved);

        var now = Now(item);
        Assert.Equal((1999, "Pelo", 1.0), (now.Year, now.Source, now.Rating));
    }

    [Theory]
    [InlineData("s1", null)]
    [InlineData(null, "1")]
    public void Undo_KeepsTheNewRecord_WhenAnotherAlbumHoldsTheOldOneByNow(string? spotify, string? tidal)
    {
        var item = Saved(tidal: "1", spotify: "s1");
        var opened = AlbumFields.Of(item);
        var saved = AlbumEdit.Save(_store, item.Uid, opened, opened.Choosing(Found("Piano Bar", "Charly García", 1984, tidal: "2")));
        Saved("Charly Garcia", "Clics Modernos", tidal: tidal, spotify: spotify);

        AlbumEdit.Undo(_store, saved);

        var now = Now(item);
        Assert.Equal(("2", null, "https://c/2.jpg"), (now.TidalId, now.SpotifyId, now.CoverUrl));
        Assert.Equal(("Charly García", "Piano Bar", 1984), (now.Artist, now.Album, now.Year));
    }

    [Fact]
    public void Undo_OfADeletedAlbum_DoesNotBringItBack()
    {
        var item = Saved();
        var opened = AlbumFields.Of(item);
        var saved = AlbumEdit.Save(_store, item.Uid, opened, opened with { Year = "1984" });
        _store.Delete(Now(item));

        AlbumEdit.Undo(_store, saved);

        Assert.Empty(_store.LoadAll());
    }

    [Fact]
    public void Save_AChosenResult_WritesTheWholeRecord_EvenWithTheLinkShownAtOpen()
    {
        var item = Saved(tidal: "1");
        var opened = AlbumFields.Of(item);
        var synced = Now(item);
        (synced.Album, synced.TidalId) = ("Piano Bar", "9");
        _store.Update(synced);
        var chosen = opened.Choosing(Found("Clics Modernos", "Charly Garcia", 1983, tidal: "1")) with { Links = opened.Links };

        Assert.Equal(EditOutcome.Saved, AlbumEdit.Save(_store, item.Uid, opened, chosen).Outcome);

        Assert.Equal(("Clics Modernos", "1"), (Now(item).Album, Now(item).TidalId));
    }

    [Fact]
    public void Save_RemovingTheLink_KeepsASyncedRename()
    {
        var item = Saved(tidal: "1");
        var opened = AlbumFields.Of(item);
        var synced = Now(item);
        (synced.Artist, synced.Album, synced.Year) = ("Charly García", "Piano Bar", 1984);
        _store.Update(synced);

        AlbumEdit.Save(_store, item.Uid, opened, opened with { Links = default });

        var now = Now(item);
        Assert.Equal(("Charly García", "Piano Bar", 1984), (now.Artist, now.Album, now.Year));
        Assert.Equal((null, null), (now.TidalId, now.CoverUrl));
    }

    [Fact]
    public void Undo_PutsTheRecordBack_WhenTheTwinWasThereBefore()
    {
        Saved(tidal: "7");
        var item = Saved(tidal: "1");
        var opened = AlbumFields.Of(item);
        var saved = AlbumEdit.Save(_store, item.Uid, opened, opened.Choosing(Found("Piano Bar", "Charly", 1984, tidal: "2")));

        Assert.Null(AlbumEdit.Undo(_store, saved));

        Assert.Equal(("Clics Modernos", "1"), (Now(item).Album, Now(item).TidalId));
    }

    [Fact]
    public void Undo_SaysWhyItCouldNot()
    {
        var item = Saved(tidal: "1");
        var opened = AlbumFields.Of(item);
        var saved = AlbumEdit.Save(_store, item.Uid, opened, opened.Choosing(Found("Piano Bar", "Charly", 1984, tidal: "2")));
        var other = Saved(tidal: "1");

        Assert.Equal(Loc.F("search.already_saved", other.Album, QueueView.StateOf(other)!), AlbumEdit.Undo(_store, saved));

        _store.Delete(Now(item));
        Assert.Equal(Loc.F("edit.already_gone", "Piano Bar"), AlbumEdit.Undo(_store, saved));
    }

    [Fact]
    public void ALinksAlbum_IsChosenByItself_OnlyWhileTheFieldsAreAsTheyWereWhenAsked()
    {
        var asked = AlbumFields.Of(Saved());
        var match = new AlbumMatch { Service = MusicService.Tidal, Id = "2", Title = "Piano Bar", Artists = ["Charly"] };
        var linked = new AlbumResult(match, "piano bar", "charly") { Pasted = match };

        Assert.Same(linked, AlbumEdit.Linked([linked], asked, asked with { }));
        Assert.Null(AlbumEdit.Linked([linked], asked, asked with { Year = "1990" }));
    }
}
