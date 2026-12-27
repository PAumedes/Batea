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
    /// <summary>
    /// A search result was chosen, so these fields are its record: Save writes all of it, whatever the dialog
    /// showed at first.
    /// </summary>
    public bool Chosen { get; init; }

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

    /// <summary>
    /// <see cref="Problem"/> as the dialog says it: a year still being typed is not complained about until
    /// it has its four digits or the box is left.
    /// </summary>
    public string? ProblemToShow(bool yearLeft) =>
        !yearLeft && Album.Trim().Length > 0 && Year.Trim().Length < 4 ? null : Problem;

    public int? ParsedYear =>
        int.TryParse(Year.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? AlbumYear.OrNull(year) : null;

    /// <summary>
    /// The fields after picking a search result: everything comes from that row, so nothing of a wrong match
    /// stays. The magazine is where the user read about it, so it is not the search's to change.
    /// </summary>
    public AlbumFields Choosing(AlbumResult result) => this with
    {
        Chosen = true,
        Artist = result.Artist,
        Album = result.Title,
        Year = AlbumYear.OrNull(result.Year)?.ToString(CultureInfo.InvariantCulture) ?? "",
        Links = new(result.CoverUrl, result.Spotify?.Id, result.Tidal?.Id),
    };
}

public enum EditOutcome { Saved, Unchanged, Deleted, Duplicate }

/// <param name="Before">The stored album before a save that wrote something, and <paramref name="Item"/> after it: what Undo needs.</param>
/// <param name="Other">For <see cref="EditOutcome.Duplicate"/>, the album that already has that link.</param>
/// <param name="Twins">Albums that already doubled the old record when it was saved over: Undo doesn't mind them.</param>
public sealed record AlbumEditResult(EditOutcome Outcome, BacklogItem? Before = null, BacklogItem? Item = null, BacklogItem? Other = null,
    IReadOnlySet<string>? Twins = null);

/// <summary>Editing a saved album, the same in both apps.</summary>
public static class AlbumEdit
{
    /// <summary>The line under "Find it again" after a search; the errors go after it.</summary>
    public static string Status(IReadOnlyList<AlbumResult> results, bool fromLink) =>
        results.Count > 0 ? Loc.T("edit.pick") : fromLink ? "" : Loc.T("search.none");

    /// <summary>
    /// The album of a pasted link: there is nothing to choose, so the dialog chooses it itself. Not when the
    /// fields changed between asking and the answer: that would overwrite what was typed meanwhile.
    /// </summary>
    public static AlbumResult? Linked(IReadOnlyList<AlbumResult> results, AlbumFields asked, AlbumFields now) =>
        asked == now ? results.FirstOrDefault(r => r.Pasted != null) : null;

    /// <summary>Says which results are saved as an album other than the one being edited.</summary>
    public static void Mark(IEnumerable<AlbumResult> results, IEnumerable<BacklogItem> all, string uid)
    {
        var others = all.Where(i => i.Uid != uid).ToList();
        foreach (var result in results) result.QueueState = QueueView.StateOf(QueueView.FindSaved(result, others));
    }

    /// <summary>
    /// Writes what the user changed, onto the album as stored now: <paramref name="opened"/> is what the dialog
    /// showed at first and <paramref name="edited"/> what it shows on Save. Artist, album, year, cover and ids
    /// describe one record, so a chosen result writes all of them; otherwise, and always for the magazine, only
    /// the fields the user changed are written, and a change synced meanwhile to another one stays. Nothing is
    /// written when there is nothing to change, so an idle Save doesn't win over another PC's edit.
    /// <paramref name="edited"/> must have no <see cref="AlbumFields.Problem"/>.
    /// </summary>
    public static AlbumEditResult Save(BacklogStore store, string uid, AlbumFields opened, AlbumFields edited)
    {
        if (edited.Problem is { } problem) throw new ArgumentException(problem, nameof(edited));
        var result = new AlbumEditResult(EditOutcome.Deleted);
        store.Modify(uid, (item, others) =>
        {
            var before = item.Copy();
            bool whole = edited.Chosen, relinked = whole || Link(opened.Links) != Link(edited.Links), changed = false;

            void Take<T>(bool write, T typed, T stored, Action<T> set)
            {
                if (!write || Equals(stored, typed)) return;
                set(typed);
                changed = true;
            }
            Take(whole || Text(opened.Artist) != Text(edited.Artist), Text(edited.Artist), item.Artist, v => item.Artist = v);
            Take(whole || Text(opened.Album) != Text(edited.Album), Text(edited.Album), item.Album, v => item.Album = v);
            // As text: a stored year nobody believes reads as none, and emptying its box must still clear it.
            Take(whole || opened.Year.Trim() != edited.Year.Trim(), edited.ParsedYear, item.Year, v => item.Year = v);
            Take(Magazine(opened) != Magazine(edited), Magazine(edited), item.Source, v => item.Source = v);
            Take(relinked, Link(edited.Links), Link(item), v => (item.CoverUrl, item.SpotifyId, item.TidalId) = v);

            if (!changed)
                result = new(EditOutcome.Unchanged);
            else if (relinked && Record(item) != Record(before) && Holder(edited.Links, item.Album, item.Artist, others) is { } other)
                result = new(EditOutcome.Duplicate, Other: other);
            else
                result = new(EditOutcome.Saved, before, item, Twins: Link(before) == Link(item) ? null
                    : others.Where(o => Holder(before, [o]) != null).Select(o => o.Uid).ToHashSet());
            return result.Outcome == EditOutcome.Saved;
        });
        return result;
    }

    /// <summary>
    /// Takes a save back without overwriting anything newer. A save that changed the link is taken back as a
    /// whole record or not at all: only while the record is still as written, and no other album has taken the
    /// old link meanwhile. Anything else goes field by field. A deleted album stays deleted.
    /// </summary>
    /// <returns>Why it could not be taken back, to show the user, when there are words for it; else null.</returns>
    public static string? Undo(BacklogStore store, AlbumEditResult saved)
    {
        if (saved is not { Before: { } before, Item: { } after }) return null;
        string? why = null;
        bool there = store.Modify(after.Uid, (item, others) =>
        {
            bool changed = false;

            void Take<T>(T old, T written, T stored, Action<T> set)
            {
                if (Equals(old, written) || !Equals(stored, written)) return;
                set(old);
                changed = true;
            }
            Take(before.Source, after.Source, item.Source, v => item.Source = v);
            if (Link(before) != Link(after))
            {
                if (Record(item) != Record(after)) return changed;
                if (Holder(before, others.Where(o => saved.Twins?.Contains(o.Uid) != true)) is { } other)
                    why = Loc.F("search.already_saved", other.Album, QueueView.StateOf(other)!);
                else
                    Take(Record(before), Record(after), Record(item), v =>
                        (item.Artist, item.Album, item.Year, (item.CoverUrl, item.SpotifyId, item.TidalId)) = v);
            }
            else
            {
                Take(before.Artist, after.Artist, item.Artist, v => item.Artist = v);
                Take(before.Album, after.Album, item.Album, v => item.Album = v);
                Take(before.Year, after.Year, item.Year, v => item.Year = v);
            }
            return changed;
        });
        return there ? why : Loc.F("edit.already_gone", after.Album);
    }

    /// <summary>Which other album this one would double, were it saved with these links; none without a link.</summary>
    private static BacklogItem? Holder(AlbumLinks links, string album, string artist, IEnumerable<BacklogItem> others) =>
        links.Any ? QueueView.FindSaved(album, artist, links.SpotifyId, links.TidalId, others) : null;

    private static BacklogItem? Holder(BacklogItem record, IEnumerable<BacklogItem> others) =>
        Holder(AlbumFields.Of(record).Links, record.Album, record.Artist, others);

    private static (string, string, int?, (string?, string?, string?)) Record(BacklogItem item) =>
        (item.Artist, item.Album, item.Year, Link(item));

    private static (string?, string?, string?) Link(BacklogItem item) => Link(AlbumFields.Of(item).Links);

    private static string Text(string typed) => QueueView.Clip(typed.Trim());

    private static string? Magazine(AlbumFields fields) => Text(fields.Magazine) is { Length: > 0 } m ? m : null;

    private static (string?, string?, string?) Link(AlbumLinks links)
    {
        static string? Set(string? s) => string.IsNullOrEmpty(s) ? null : s;
        return (Set(links.CoverUrl), Set(links.SpotifyId), Set(links.TidalId));
    }
}
