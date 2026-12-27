using Queueify.Models;

namespace Queueify.Services;

/// <summary>What a pasted link points at. A short link hides it behind a redirect.</summary>
public enum LinkKind { Album, NotAnAlbum, Short }

/// <summary>
/// A Spotify or Tidal link found in pasted text. Only <see cref="Id"/> is ever used, with the service's
/// own API: the pasted address is never opened.
/// </summary>
public sealed record AlbumLink(LinkKind Kind, MusicService Service, string Id = "")
{
    private const string Punctuation = "<>()[]{}\"'“”‘’«».,;:!?";

    /// <summary>
    /// The link in <paramref name="text"/>, which may be a whole shared message: the first album there is,
    /// else the first other link to either service. Null when it holds none, so it is ordinary text.
    /// </summary>
    public static AlbumLink? Parse(string text)
    {
        AlbumLink? other = null;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var link = Read(word.Trim(Punctuation.ToCharArray()));
            if (link?.Kind == LinkKind.Album) return link;
            other ??= link;
        }
        return other;
    }

    private static AlbumLink? Read(string word)
    {
        if (word.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = word.Split('?')[0].Split(':');
            if (parts.Length < 3) return null;
            return parts is [_, "album", var id] ? Spotify(id) : new(LinkKind.NotAnAlbum, MusicService.Spotify);
        }
        if (word.StartsWith("tidal://", StringComparison.OrdinalIgnoreCase))
            return Tidal(word["tidal://".Length..].Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries));

        // Addresses are often copied without their scheme.
        if (!Uri.TryCreate(word.Contains("://") ? word : "https://" + word, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.UserInfo.Length > 0 || !uri.IsDefaultPort)
            return null;

        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Whole host names only: a look-alike is not the service. Written with their slashes, so that
        // none of them reads as a string-table key.
        return ("//" + uri.Host.ToLowerInvariant()) switch
        {
            "//open.spotify.com" => (path is [var intl, .. var rest] && intl.StartsWith("intl-", StringComparison.Ordinal) ? rest : path)
                is ["album", var id] ? Spotify(id) : new(LinkKind.NotAnAlbum, MusicService.Spotify),
            "//tidal.com" or "//www.tidal.com" or "//listen.tidal.com" => Tidal(path is ["browse", .. var rest] ? rest : path),
            "//spotify.link" or "//spotify.app.link" => new(LinkKind.Short, MusicService.Spotify),
            _ => null,
        };
    }

    private static AlbumLink Spotify(string id) => id.Length == 22 && PlayLinks.IsPlainId(id)
        ? new(LinkKind.Album, MusicService.Spotify, id)
        : new(LinkKind.NotAnAlbum, MusicService.Spotify);

    /// <summary>"album/123", with whatever follows it ("/u", "/track/456").</summary>
    private static AlbumLink Tidal(string[] path) =>
        path is ["album", var id, ..] && PlayLinks.IsPlainId(id) && id.All(char.IsAsciiDigit)
            ? new(LinkKind.Album, MusicService.Tidal, id)
            : new(LinkKind.NotAnAlbum, MusicService.Tidal);
}
