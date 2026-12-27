using AngleSharp.Dom;
using Bunit;
using Queueify.Models;
using Queueify.Services;
using Queueify.Web.Components.Shared;

namespace Queueify.Web.Tests;

public sealed class AlbumEditorTests : WebComponentTests
{
    private BacklogItem Stored(BacklogItem item) => Stores.QueueOf("alice").FindByUid(item.Uid)!;

    private static IElement Button(IRenderedComponent<QueueBrowser> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text);

    private IRenderedComponent<QueueBrowser> Editing(bool listened = false)
    {
        var cut = Render<QueueBrowser>(p => p.Add(c => c.Listened, listened));
        Button(cut, Loc.T("menu.edit")).Click();
        return cut;
    }

    private static string? Value(IRenderedComponent<QueueBrowser> cut, string id) => cut.Find(id).GetAttribute("value");

    private static AlbumMatch Tidal(string id, string title, int year) =>
        new() { Service = MusicService.Tidal, Id = id, Title = title, Artists = ["Charly García"], Year = year };

    private static void Search(IRenderedComponent<QueueBrowser> cut, string text)
    {
        cut.Find("#qe-find").Input(text);
        cut.Find("#q-edit-search").Submit();
    }

    [Fact]
    public void Edit_opens_a_dialog_with_the_album_and_where_it_is_linked()
    {
        Seed("Charly Garcia", "Clics Modernos", 1983, "Pelo", tidal: "1");

        var cut = Editing();

        Assert.Equal("Charly Garcia", Value(cut, "#qe-artist"));
        Assert.Equal("Clics Modernos", Value(cut, "#qe-album"));
        Assert.Equal("1983", Value(cut, "#qe-year"));
        Assert.Equal("Pelo", Value(cut, "#qe-magazine"));
        Assert.Equal("Charly Garcia Clics Modernos", Value(cut, "#qe-find"));
        Assert.Contains(Loc.F("edit.linked_one", "Tidal"), cut.Find("dialog").TextContent);
    }

    [Fact]
    public void Save_stores_the_change_shows_it_and_can_be_undone()
    {
        var item = Seed("Charly Garcia", "Clics Modernos", 1983);
        var cut = Editing();

        cut.Find("#qe-artist").Input("Charly García");
        cut.Find("#qe-year").Input("1984");
        cut.Find("#q-edit-form").Submit();

        Assert.Empty(cut.FindAll("dialog"));
        Assert.Contains("Charly García", cut.Find(".q-row").TextContent);
        Assert.Equal(1984, Stored(item).Year);
        Assert.Equal(Loc.F("edit.saved", "Clics Modernos"), Toasts.Current!.Message);

        cut.InvokeAsync(Toasts.Current!.Action!);
        Assert.Equal(("Charly Garcia", 1983), (Stored(item).Artist, Stored(item).Year));
        cut.WaitForAssertion(() => Assert.Contains("1983", cut.Find(".q-row").TextContent));
    }

    [Fact]
    public void Cancel_stores_nothing()
    {
        var item = Seed("Charly Garcia", "Clics Modernos", 1983);
        var before = Stored(item).UpdatedAt;
        var cut = Editing();

        cut.Find("#qe-year").Input("1999");
        cut.Find("#qe-cancel").Click();

        Assert.Empty(cut.FindAll("dialog"));
        Assert.Equal((1983, before), (Stored(item).Year!.Value, Stored(item).UpdatedAt));
        Assert.Null(Toasts.Current);
    }

    [Fact]
    public void An_invalid_field_disables_Save_and_says_why()
    {
        Seed("Charly Garcia", "Clics Modernos", 1983);
        var cut = Editing();

        cut.Find("#qe-album").Input("");
        Assert.True(cut.Find("#qe-save").HasAttribute("disabled"));
        Assert.Contains(Loc.T("edit.need_album"), cut.Find("#qe-problem").TextContent);

        cut.Find("#qe-album").Input("Clics");
        cut.Find("#qe-year").Input("83");
        cut.Find("#qe-year").Blur();
        Assert.True(cut.Find("#qe-save").HasAttribute("disabled"));
        Assert.Contains(Loc.F("edit.bad_year", 1000, 3000), cut.Find("#qe-problem").TextContent);
    }

    [Fact]
    public void An_album_deleted_meanwhile_is_not_stored_and_says_so()
    {
        var item = Seed("Charly Garcia", "Clics Modernos", 1983);
        var cut = Editing();
        var store = Stores.QueueOf("alice");
        store.Delete(store.FindByUid(item.Uid)!);

        cut.Find("#qe-year").Input("1984");
        cut.Find("#q-edit-form").Submit();

        Assert.Empty(cut.FindAll("dialog"));
        Assert.Empty(store.LoadAll());
        Assert.Equal(Loc.F("edit.gone", "Clics Modernos"), Toasts.Current!.Message);
    }

    [Fact]
    public void Find_it_again_fills_the_fields_from_the_chosen_row_and_skips_albums_saved_already()
    {
        SaveKeys();
        var item = Seed("Charly", "Clics", 1999, "Pelo", spotify: "wrong");
        Seed("Charly García", "Piano Bar", 1984, tidal: "2", daysAgo: -1);
        Catalogs.Tidal = [Tidal("1", "Clics Modernos", 1983), Tidal("2", "Piano Bar", 1984)];
        var cut = Editing();

        Search(cut, "charly garcia");

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("dialog li.q-result").Count));
        var saved = cut.FindAll("dialog li.q-result").Single(li => li.TextContent.Contains("Piano Bar"));
        Assert.Contains(Loc.T("search.state.queued"), saved.TextContent);
        Assert.Null(saved.QuerySelector("button"));

        cut.Find("dialog li.q-result button").Click();

        Assert.Equal(("Charly García", "Clics Modernos", "1983", "Pelo"),
            (Value(cut, "#qe-artist"), Value(cut, "#qe-album"), Value(cut, "#qe-year"), Value(cut, "#qe-magazine")));
        Assert.Equal("wrong", Stored(item).SpotifyId);   // nothing is stored before Save

        cut.Find("#q-edit-form").Submit();
        Assert.Equal(("1", null, "Clics Modernos"), (Stored(item).TidalId, Stored(item).SpotifyId, Stored(item).Album));
    }

    [Fact]
    public void Without_keys_the_search_says_why_and_the_fields_still_work()
    {
        var item = Seed("Charly", "Clics");
        var cut = Editing();

        Search(cut, "charly clics");

        cut.WaitForAssertion(() => Assert.Contains(Loc.T("search.no_service"), cut.Find("dialog").TextContent));
        cut.Find("#qe-album").Input("Clics Modernos");
        cut.Find("#q-edit-form").Submit();
        Assert.Equal("Clics Modernos", Stored(item).Album);
    }

    [Fact]
    public void Removing_the_link_is_stored_on_Save()
    {
        var item = Seed("Charly", "Clics", tidal: "1");
        var cut = Editing();

        cut.Find("#qe-remove").Click();

        Assert.Contains(Loc.T("item.no_link"), cut.Find("dialog").TextContent);
        cut.Find("#q-edit-form").Submit();
        Assert.Null(Stored(item).TidalId);
    }

    [Fact]
    public void A_pasted_link_fills_the_fields_at_once_and_clears_the_list()
    {
        SaveKeys();
        var item = Seed("Charly", "Clics", spotify: "wrong");
        Catalogs.Linked = Tidal("123", "Clics Modernos", 1983);
        var cut = Editing();

        Search(cut, "https://tidal.com/album/123");

        cut.WaitForAssertion(() => Assert.Equal("Clics Modernos", Value(cut, "#qe-album")));
        Assert.Empty(cut.FindAll("dialog li.q-result"));
        Assert.Contains(Loc.F("edit.filled", "Clics Modernos"), cut.Find("dialog").TextContent);
        Assert.Equal("wrong", Stored(item).SpotifyId);
    }

    [Fact]
    public void Opening_an_album_deleted_meanwhile_says_so()
    {
        var item = Seed("Charly", "Clics");
        var cut = Render<QueueBrowser>();
        var store = Stores.QueueOf("alice");
        store.Delete(store.FindByUid(item.Uid)!);

        Button(cut, Loc.T("menu.edit")).Click();

        Assert.Empty(cut.FindAll("dialog"));
        Assert.Equal(Loc.F("edit.already_gone", "Clics"), Toasts.Current!.Message);
    }

    [Fact]
    public void A_half_typed_year_waits_until_the_box_is_left()
    {
        Seed("Charly", "Clics");
        var cut = Editing();

        cut.Find("#qe-year").Input("19");
        Assert.True(cut.Find("#qe-save").HasAttribute("disabled"));
        Assert.Empty(cut.Find("#qe-problem").TextContent.Trim());

        cut.Find("#qe-year").Blur();
        Assert.Contains(Loc.F("edit.bad_year", 1000, 3000), cut.Find(".q-dialog-actions #qe-problem").TextContent);
        Assert.Equal("qe-problem", cut.Find("#qe-save").GetAttribute("aria-describedby"));
    }

    [Fact]
    public void The_already_saved_refusal_goes_away_on_typing()
    {
        SaveKeys();
        Seed("Charly", "Clics");
        Catalogs.Tidal = [Tidal("2", "Piano Bar", 1984)];
        var cut = Editing();
        Search(cut, "piano bar");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("dialog li.q-result button")));
        cut.Find("dialog li.q-result button").Click();
        Seed("Charly García", "Piano Bar", tidal: "2");

        cut.Find("#q-edit-form").Submit();
        Assert.NotEmpty(cut.Find("#qe-problem").TextContent.Trim());

        cut.Find("#qe-magazine").Input("Pelo");
        Assert.Empty(cut.Find("#qe-problem").TextContent.Trim());
    }

    [Fact]
    public void An_undo_that_fails_says_so()
    {
        var cut = Render<Snackbar>();
        cut.InvokeAsync(() => Toasts.Show(new Services.Toast("Deleted", "Undo", () => throw new IOException("disk full"))));

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Undo").Click();

        Assert.Equal(Loc.F("error.save", "disk full"), Toasts.Current!.Message);
    }

    [Fact]
    public void Enter_on_an_incomplete_year_says_why()
    {
        Seed("Charly", "Clics");
        var cut = Editing();

        cut.Find("#qe-year").Input("19");
        cut.Find("#qe-year").KeyDown("Enter");

        Assert.Contains(Loc.F("edit.bad_year", 1000, 3000), cut.Find("#qe-problem").TextContent);
    }

    [Fact]
    public void An_undo_that_cannot_restore_says_why()
    {
        var item = Seed("Charly", "Clics", 1983);
        var cut = Editing();
        cut.Find("#qe-year").Input("1984");
        cut.Find("#q-edit-form").Submit();
        var store = Stores.QueueOf("alice");
        store.Delete(store.FindByUid(item.Uid)!);

        cut.InvokeAsync(Toasts.Current!.Action!);

        Assert.Equal(Loc.F("edit.already_gone", "Clics"), Toasts.Current!.Message);
    }

    [Fact]
    public void A_listened_album_can_be_edited_and_stays_listened()
    {
        var item = Seed("Charly", "Clics");
        Queue.LoadAsync().GetAwaiter().GetResult();
        Queue.SetListened(Queue.All.Single(), true);
        var cut = Editing(listened: true);

        cut.Find("#qe-album").Input("Clics Modernos");
        cut.Find("#q-edit-form").Submit();

        Assert.True(Stored(item).IsListened);
        Assert.Equal(["Clics Modernos"], Titles(cut));
    }
}
