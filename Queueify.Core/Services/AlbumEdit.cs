using System.Globalization;
using Queueify.Models;

namespace Queueify.Services;

/// <summary>Where a saved album is on the services, and its cover. They change together: all three describe one record.</summary>
public readonly record struct AlbumLinks(string? CoverUrl, string? SpotifyId, string? TidalId)
{
    public bool Any => !string.IsNullOrEmpty(SpotifyId) || !string.IsNullOrEmpty(TidalId);

    public string Label => !Any ? Loc.T("item.no_link")
        : string.IsNullOrEmpty(SpotifyId) ? Loc.F("edit.linked_one", MusicService.Tidal)
        : string.IsNullOrEmpty(TidalId) ? Loc.F("edit.linked_one", MusicService.Spotify)
        : Loc.T("edit.linked_both");
}

/// <summary>What the edit dialog shows of a saved album, as typed: the year is text until it is saved.</summary>
public sealed record AlbumFields(string Artist, string Album, string Year, string Magazine, AlbumLinks Links)
{
    public static AlbumFields Of(BacklogItem item) => new(item.Artist, item.Album,
        item.Year?.ToString(CultureInfo.InvariantCulture) ?? "", item.Source ?? "",
        new(item.CoverUrl, item.SpotifyId, item.TidalId));

    /// <summary>What "Find it again" starts with.</summary>
    public string Query => $"{Artist} {Album}".Trim();

    /// <summary>Why this can't be saved, to show the user; null when it can.</summary>
    public string? Problem =>
        Album.Trim().Length == 0 ? Loc.T("edit.need_album")
        : Year.Trim().Length > 0 && ParsedYear == null ? Loc.F("edit.bad_year", AlbumYear.Min, AlbumYear.Max)
        : null;

    public int? ParsedYear =>
        int.TryParse(Year.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? AlbumYear.OrNull(year) : null;

    /// <summary>
    /// The fields after picking a search result: everything comes from that row, so nothing of a wrong match
    /// stays. The magazine is where the user read about it, so it is not the search's to change.
    /// </summary>
    public AlbumFields Choosing(AlbumResult result) => this with
    {
        Artist = result.Artist,
        Album = result.Title,
        Year = result.Year?.ToString(CultureInfo.InvariantCulture) ?? "",
        Links = new(result.CoverUrl, result.Spotify?.Id, result.Tidal?.Id),
    };
}

public enum EditOutcome { Saved, Unchanged, Deleted, Duplicate }

/// <param name="Before">The stored album before a save that wrote something, and <paramref name="Item"/> after it: what Undo needs.</param>
/// <param name="Other">For <see cref="EditOutcome.Duplicate"/>, the album that already has that link.</param>
public sealed record AlbumEditResult(EditOutcome Outcome, BacklogItem? Before = null, BacklogItem? Item = null, BacklogItem? Other = null);

/// <summary>Editing a saved album, the same in both apps.</summary>
public static class AlbumEdit
{
    /// <summary>The line under "Find it again" after a search; the errors go after it.</summary>
    public static string Status(IReadOnlyList<AlbumResult> results, bool fromLink) =>
        results.Count > 0 ? Loc.T("edit.pick") : fromLink ? "" : Loc.T("search.none");

    /// <summary>Says which results are saved as an album other than the one being edited.</summary>
    public static void Mark(IEnumerable<AlbumResult> results, IEnumerable<BacklogItem> all, string uid)
    {
        var others = all.Where(i => i.Uid != uid).ToList();
        foreach (var result in results) result.QueueState = QueueView.StateOf(QueueView.FindSaved(result, others));
    }

    /// <summary>
    /// Writes what the user changed, onto the album as stored now: <paramref name="opened"/> is what the dialog
    /// showed at first and <paramref name="edited"/> what it shows on Save, so a change synced meanwhile to
    /// another field stays. Nothing is written when there is nothing to change, so an idle Save doesn't win
    /// over another PC's edit. <paramref name="edited"/> must have no <see cref="AlbumFields.Problem"/>.
    /// </summary>
    public static AlbumEditResult Save(BacklogStore store, string uid, AlbumFields opened, AlbumFields edited)
    {
        if (edited.Problem is { } problem) throw new ArgumentException(problem, nameof(edited));
        if (store.FindByUid(uid) is not { Deleted: false } item) return new(EditOutcome.Deleted);
        var before = store.FindByUid(uid)!;
        bool changed = false;

        void Take<T>(T shown, T typed, T stored, Action<T> set)
        {
            if (Equals(shown, typed) || Equals(stored, typed)) return;
            set(typed);
            changed = true;
        }
        Take(Text(opened.Artist), Text(edited.Artist), item.Artist, v => item.Artist = v);
        Take(Text(opened.Album), Text(edited.Album), item.Album, v => item.Album = v);
        Take(opened.ParsedYear, edited.ParsedYear, item.Year, v => item.Year = v);
        Take(Magazine(opened), Magazine(edited), item.Source, v => item.Source = v);
        Take(Link(opened.Links), Link(edited.Links), Link(AlbumFields.Of(item).Links),
            v => (item.CoverUrl, item.SpotifyId, item.TidalId) = v);

        if (!changed) return new(EditOutcome.Unchanged);
        if (Link(edited.Links) != Link(opened.Links) && edited.Links.Any
            && QueueView.FindSaved(item.Album, item.Artist, edited.Links.SpotifyId, edited.Links.TidalId,
                store.LoadAll().Where(i => i.Uid != uid)) is { } other)
            return new(EditOutcome.Duplicate, Other: other);

        store.Update(item);
        return new(EditOutcome.Saved, before, item);
    }

    /// <summary>
    /// Takes a save back, field by field: one that was changed again since (here or by a sync) keeps the newer
    /// value, and a deleted album stays deleted. The old link is not put back when another album has taken it
    /// meanwhile, as two rows would hold the same one.
    /// </summary>
    public static void Undo(BacklogStore store, AlbumEditResult saved)
    {
        if (saved is not { Before: { } before, Item: { } after }) return;
        if (store.FindByUid(after.Uid) is not { Deleted: false } item) return;
        bool changed = false;

        void Take<T>(T old, T written, T stored, Action<T> set)
        {
            if (Equals(old, written) || !Equals(stored, written)) return;
            set(old);
            changed = true;
        }
        Take(before.Artist, after.Artist, item.Artist, v => item.Artist = v);
        Take(before.Album, after.Album, item.Album, v => item.Album = v);
        Take(before.Year, after.Year, item.Year, v => item.Year = v);
        Take(before.Source, after.Source, item.Source, v => item.Source = v);
        if (!store.LoadAll().Any(other => other.Uid != item.Uid
                && ((before.HasSpotify && other.SpotifyId == before.SpotifyId) || (before.HasTidal && other.TidalId == before.TidalId))))
            Take(AlbumFields.Of(before).Links, AlbumFields.Of(after).Links, AlbumFields.Of(item).Links,
                v => (item.CoverUrl, item.SpotifyId, item.TidalId) = (v.CoverUrl, v.SpotifyId, v.TidalId));

        if (changed) store.Update(item);
    }

    private static string Text(string typed) => QueueView.Clip(typed.Trim());

    private static string? Magazine(AlbumFields fields) => Text(fields.Magazine) is { Length: > 0 } m ? m : null;

    private static (string?, string?, string?) Link(AlbumLinks links)
    {
        static string? Set(string? s) => string.IsNullOrEmpty(s) ? null : s;
        return (Set(links.CoverUrl), Set(links.SpotifyId), Set(links.TidalId));
    }
}
