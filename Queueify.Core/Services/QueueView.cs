using Queueify.Models;

namespace Queueify.Services;

/// <summary>An album typed by hand.</summary>
public sealed record TypedAlbum(string Artist, string Album, int? Year);

/// <summary>What the queue pages list and how the add box reads what was typed: pure, so every front end agrees.</summary>
public static class QueueView
{
    /// <summary>The orders offered, in menu order; "oldest" is also the fallback for anything unknown.</summary>
    public static readonly IReadOnlyList<string> SortKeys = ["oldest", "newest", "artist", "year", "source"];

    /// <summary>The pending (or listened) albums that match <paramref name="filter"/>, in the chosen order.</summary>
    public static List<BacklogItem> Apply(IEnumerable<BacklogItem> all, bool listened, string filter, string sort)
    {
        var words = Matcher.Normalize(filter);
        var items = all
            .Where(i => !i.Deleted && i.IsListened == listened)
            .Where(i => words.Length == 0 || Matcher.Normalize($"{i.Artist} {i.Album} {i.Source} {i.Year}").Contains(words));

        var text = StringComparer.Create(Loc.Culture, ignoreCase: true);
        items = sort switch
        {
            "newest" => items.OrderByDescending(Added),
            "artist" => items.OrderBy(i => i.Artist, text).ThenBy(i => i.Year),
            "year" => items.OrderBy(i => i.Year ?? int.MaxValue).ThenBy(i => i.Artist, text),
            "source" => items.OrderBy(i => i.Source ?? "￿", text).ThenBy(Added),
            _ => listened ? items.OrderByDescending(i => LocalDates.Utc(i.ListenedAt!.Value)) : items.OrderBy(Added),
        };
        return items.ToList();

        static DateTime Added(BacklogItem i) => LocalDates.Utc(i.AddedAt);
    }

    private const int SearchedLength = 500;

    /// <summary>
    /// What is searched or saved of typed text that is no link. The boxes hold more, so that a long shared
    /// message keeps its whole link: a Tidal id cut short is another album's.
    /// </summary>
    public static string Clip(string typed) => Clip(typed, SearchedLength);

    private static string Clip(string s, int length) => s.Length <= length ? s
        : s[..(length > 0 && char.IsHighSurrogate(s[length - 1]) ? length - 1 : length)];

    /// <summary>
    /// What a paste puts into a one-line box, which by itself keeps only the first line: the lines joined
    /// with spaces, as much as fits once the selection is gone.
    /// </summary>
    public static string Pasted(int boxLength, int selectionLength, string clipboard, int maxLength) =>
        Clip(clipboard.ReplaceLineEndings(" "), Math.Max(maxLength - (boxLength - selectionLength), 0));

    /// <summary>
    /// What "Add without a link" saves from the typed line: "Artist - Album 1999" is split, anything
    /// else is kept whole as the album. Null when nothing was typed, or a link: that is not a name.
    /// </summary>
    public static TypedAlbum? ParseTyped(string typed)
    {
        if (AlbumLink.Parse(typed) != null) return null;
        var (text, year) = Matcher.ExtractYear(Clip(typed.Trim()));
        if (text.Length == 0) return null;
        var parts = text.Split([" - ", " – ", " — "], 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 ? new(parts[0], parts[1], year) : new("", text, year);
    }

    /// <summary>The saved album a search result is already, by service link or by name; null when it is new.</summary>
    public static BacklogItem? FindSaved(AlbumResult result, IEnumerable<BacklogItem> saved) =>
        FindSaved(result.Title, result.Artist, result.Spotify?.Id, result.Tidal?.Id, saved);

    /// <summary>The same, for an album known by its parts.</summary>
    public static BacklogItem? FindSaved(string album, string artist, string? spotifyId, string? tidalId, IEnumerable<BacklogItem> saved)
    {
        var title = Matcher.Key(album);
        var by = Matcher.Normalize(artist);
        return saved.FirstOrDefault(i =>
            (!string.IsNullOrEmpty(spotifyId) && i.SpotifyId == spotifyId) ||
            (!string.IsNullOrEmpty(tidalId) && i.TidalId == tidalId) ||
            (Matcher.Key(i.Album) == title && Matcher.Normalize(i.Artist) == by));
    }

    /// <summary>What a search row says about an album that is already saved.</summary>
    public static string? StateOf(BacklogItem? saved) =>
        saved == null ? null : saved.IsListened ? Loc.T("search.state.listened") : Loc.T("search.state.queued");
}
