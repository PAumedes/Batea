using Queueify.Models;
using Queueify.Services;

namespace Queueify.Tests;

/// <summary>The links Play opens: the installed app first, the web player as the fallback.</summary>
public class PlayLinksTests
{
    [Fact]
    public void Spotify_HasAnAppLinkAndAWebFallback()
    {
        var link = PlayLinks.For(MusicService.Spotify, "4aawyAB9vmqN3uQ7FjRGTy");
        Assert.Equal("spotify:album:4aawyAB9vmqN3uQ7FjRGTy", link.App);
        Assert.Equal("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy", link.Web);
    }

    [Fact]
    public void Tidal_HasAnAppLinkAndAWebFallback()
    {
        var link = PlayLinks.For(MusicService.Tidal, "12345");
        Assert.Equal("tidal://album/12345", link.App);
        Assert.Equal("https://tidal.com/album/12345", link.Web);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("x?y=1")]
    [InlineData("a b")]
    [InlineData("")]
    public void AnIdThatIsNotAPlainToken_IsRefused(string id) =>
        Assert.Null(PlayLinks.Of(new BacklogItem { SpotifyId = id }, MusicService.Spotify));

    [Fact]
    public void AnAlbumHasOneIdPerService()
    {
        var item = new BacklogItem { SpotifyId = "sp", TidalId = "td" };
        Assert.Equal("sp", item.IdFor(MusicService.Spotify));
        Assert.Equal("td", item.IdFor(MusicService.Tidal));
        Assert.Null(new BacklogItem().IdFor(MusicService.Tidal));
    }

    [Fact]
    public void AServiceWithoutItsOwnCase_IsAnError_NotTidal()
    {
        var unknown = (MusicService)99;
        Assert.Throws<ArgumentOutOfRangeException>(() => new BacklogItem { TidalId = "td" }.IdFor(unknown));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlayLinks.For(unknown, "td"));
    }

    [Theory]
    [InlineData(MusicService.Tidal, "sp", null, MusicService.Spotify)]
    [InlineData(MusicService.Spotify, null, "td", MusicService.Tidal)]
    [InlineData(MusicService.Spotify, "sp", "td", MusicService.Spotify)]
    [InlineData(MusicService.Tidal, "sp", "td", MusicService.Tidal)]
    public void PlayGoesToThePreferredServiceThatHasTheAlbum(MusicService preferred, string? spotify, string? tidal, MusicService plays)
    {
        var item = new BacklogItem { SpotifyId = spotify, TidalId = tidal };
        var before = BacklogItem.Preferred;
        try
        {
            BacklogItem.Preferred = preferred;
            Assert.Equal(plays, item.PlayService);
        }
        finally { BacklogItem.Preferred = before; }
    }

    [Fact]
    public void AnAlbumOnNoServiceHasNothingToPlay() => Assert.Null(new BacklogItem { SpotifyId = "" }.PlayService);

    [Fact]
    public void Of_UsesThePreferredServiceWhenTheAlbumIsOnBoth()
    {
        var item = new BacklogItem { SpotifyId = "sp", TidalId = "td" };
        Assert.Equal("https://tidal.com/album/td", PlayLinks.Of(item, MusicService.Tidal)!.Web);
        Assert.Equal("https://open.spotify.com/album/sp", PlayLinks.Of(item, MusicService.Spotify)!.Web);
    }

    [Fact]
    public void Of_FallsBackToTheOnlyServiceThereIs()
    {
        Assert.Equal("https://tidal.com/album/td", PlayLinks.Of(new BacklogItem { TidalId = "td" }, MusicService.Spotify)!.Web);
        Assert.Null(PlayLinks.Of(new BacklogItem(), MusicService.Tidal));
    }
}
