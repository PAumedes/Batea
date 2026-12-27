using Queueify.Models;
using Queueify.Services;

namespace Queueify.Tests;

/// <summary>Which pasted texts are links to the two services, and what they point at.</summary>
public class AlbumLinkTests
{
    private const string Sp = "4aawyAB9vmqN3uQ7FjRGTy";

    [Theory]
    [InlineData("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy?si=abc&nd=1#x")]
    [InlineData("https://open.spotify.com/intl-es/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("https://open.spotify.com/intl-pt-BR/album/4aawyAB9vmqN3uQ7FjRGTy/")]
    [InlineData("http://OPEN.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("spotify:album:4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("  Listen to this! https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy?si=a ")]
    [InlineData("Clics Modernos (https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy).")]
    [InlineData("mirá <https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy>, buenísimo")]
    // Glued to what comes before, or with something stuck on after the id.
    [InlineData("[Signos](https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy)")]
    [InlineData("Mirá:https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("estohttps://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("*https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy*")]
    [InlineData("🎵https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy🎵")]
    [InlineData("acá\u200Bspotify:album:4aawyAB9vmqN3uQ7FjRGTy\u200B")]
    [InlineData("https://open.spotify.com./album/4aawyAB9vmqN3uQ7FjRGTy…")]
    [InlineData("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy—")]
    [InlineData("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy。")]
    [InlineData("open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy?context=spotify:playlist:x")]
    [InlineData("(open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy?context=spotify:playlist:x)")]
    [InlineData("https://play.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("first https://open.spotify.com/track/4aawyAB9vmqN3uQ7FjRGTy then\nhttps://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    public void Spotify_album_links(string text) =>
        Assert.Equal(new AlbumLink(LinkKind.Album, MusicService.Spotify, Sp), AlbumLink.Parse(text));

    [Theory]
    [InlineData("https://tidal.com/album/77646169")]
    [InlineData("https://www.tidal.com/album/77646169")]
    [InlineData("https://tidal.com/browse/album/77646169")]
    [InlineData("https://tidal.com/browse/album/77646169?u")]
    [InlineData("https://tidal.com/album/77646169/u")]
    [InlineData("https://tidal.com/album/77646169/track/77646170")]
    [InlineData("https://listen.tidal.com/album/77646169")]
    [InlineData("tidal.com/album/77646169")]
    [InlineData("tidal://album/77646169")]
    [InlineData("Signos by Soda Stereo https://tidal.com/album/77646169/u")]
    public void Tidal_album_links(string text) =>
        Assert.Equal(new AlbumLink(LinkKind.Album, MusicService.Tidal, "77646169"), AlbumLink.Parse(text));

    [Theory]
    [InlineData("https://open.spotify.com/track/4aawyAB9vmqN3uQ7FjRGTy", MusicService.Spotify)]
    [InlineData("https://open.spotify.com/intl-es/artist/4aawyAB9vmqN3uQ7FjRGTy", MusicService.Spotify)]
    [InlineData("https://open.spotify.com/playlist/4aawyAB9vmqN3uQ7FjRGTy?si=a", MusicService.Spotify)]
    [InlineData("https://open.spotify.com/", MusicService.Spotify)]
    [InlineData("https://open.spotify.com/album/tooShort", MusicService.Spotify)]
    [InlineData("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRG_y", MusicService.Spotify)]
    [InlineData("https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy/extra", MusicService.Spotify)]
    [InlineData("spotify:track:4aawyAB9vmqN3uQ7FjRGTy", MusicService.Spotify)]
    [InlineData("spotify:user:someone:playlist:4aawyAB9vmqN3uQ7FjRGTy", MusicService.Spotify)]
    [InlineData("https://tidal.com/browse/track/77646170", MusicService.Tidal)]
    [InlineData("https://tidal.com/browse/playlist/1b418bb8-90a7-4f87-901d-707993838346", MusicService.Tidal)]
    [InlineData("https://tidal.com/album/abc", MusicService.Tidal)]
    [InlineData("https://tidal.com/album/", MusicService.Tidal)]
    [InlineData("tidal://track/77646170", MusicService.Tidal)]
    public void Other_things_on_the_services_are_not_albums(string text, MusicService service) =>
        Assert.Equal(new AlbumLink(LinkKind.NotAnAlbum, service), AlbumLink.Parse(text));

    [Theory]
    [InlineData("https://spotify.link/AbCdEf123")]
    [InlineData("check this spotify.app.link/xyz")]
    public void Short_links_hide_what_they_point_at(string text) =>
        Assert.Equal(new AlbumLink(LinkKind.Short, MusicService.Spotify), AlbumLink.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("Charly García Clics Modernos 1983")]
    [InlineData("Spotify: the album")]
    [InlineData("Tidal - album/123")]
    [InlineData("https://evil-spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("https://open.spotify.com.evil.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("https://open.spotify.com@evil.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("https://evil.com/https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("https://evil.com/?u=spotify:album:4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("https://nottidal.com/album/123")]
    [InlineData("https://tidal.com.evil.com/album/123")]
    [InlineData("ftp://tidal.com/album/123")]
    [InlineData("https://user@open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy")]
    [InlineData("https://open.spotify.com:444/album/4aawyAB9vmqN3uQ7FjRGTy")]
    // A service's name in a sentence: without a scheme it takes a path to be a link.
    [InlineData("Tidal.com sessions")]
    [InlineData("Live at open.spotify.com")]
    [InlineData("https://[not a url")]
    public void Anything_else_is_ordinary_text(string text) => Assert.Null(AlbumLink.Parse(text));
}
