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
    private static readonly string[] Schemes = ["https://", "http://", "spotify:", "tidal://"];

    // Written with their slashes, so that none of them reads as a string-table key.
    private static readonly string[] SpotifyHosts = ["//open.spotify.com", "//play.spotify.com"];
    private static readonly string[] TidalHosts = ["//tidal.com", "//www.tidal.com", "//listen.tidal.com"];
    private static readonly string[] ShortHosts = ["//spotify.link", "//spotify.app.link"];

    /// <summary>
    /// The link in <paramref name="text"/>, which may be a whole shared message: the first album there is,
    /// else the first other link to either service. Null when it holds none, so it is ordinary text.
    /// </summary>
    public static AlbumLink? Parse(string text)
    {
        AlbumLink? other = null;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var link = Read(Cut(word));
            if (link?.Kind == LinkKind.Album) return link;
            other ??= link;
        }
        return other;
    }

    /// <summary>
    /// The address inside a word. Text, brackets or an emoji may be stuck to either side of it: it starts at
    /// the first scheme (so an address inside another one is not taken), and ends at its last letter, digit
    /// or slash. One that already starts with a service's host keeps what its query says.
    /// </summary>
    private static string Cut(string word)
    {
        var start = 0;
        while (start < word.Length && !char.IsAsciiLetterOrDigit(word[start])) start++;

        var rest = "//" + word[start..];
        var query = SpotifyHosts.Concat(TidalHosts).Concat(ShortHosts).Any(h => rest.StartsWith(h + "/", StringComparison.OrdinalIgnoreCase))
            ? word.IndexOf('?')
            : -1;
        var scheme = Schemes.Select(s => word.IndexOf(s, StringComparison.OrdinalIgnoreCase))
            .Where(i => i >= 0 && (query < 0 || i < query)).DefaultIfEmpty(-1).Min();
        if (scheme >= 0) start = scheme;

        var end = word.Length;
        while (end > start && !char.IsAsciiLetterOrDigit(word[end - 1]) && word[end - 1] != '/') end--;
        return word[start..end];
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
        var bare = !word.Contains("://");
        if (!Uri.TryCreate(bare ? "https://" + word : word, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.UserInfo.Length > 0 || !uri.IsDefaultPort)
            return null;

        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (bare && path.Length == 0) return null;   // "Tidal.com sessions" only names the service

        // Whole host names only: a look-alike is not the service.
        var host = "//" + uri.Host.TrimEnd('.').ToLowerInvariant();
        if (SpotifyHosts.Contains(host))
            return (path is [var intl, .. var rest] && intl.StartsWith("intl-", StringComparison.Ordinal) ? rest : path)
                is ["album", var id] ? Spotify(id) : new(LinkKind.NotAnAlbum, MusicService.Spotify);
        if (TidalHosts.Contains(host)) return Tidal(path is ["browse", .. var after] ? after : path);
        return ShortHosts.Contains(host) ? new(LinkKind.Short, MusicService.Spotify) : null;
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
