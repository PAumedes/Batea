using Queueify.Models;

namespace Queueify.Services;

/// <summary>The merged rows, what went wrong per service, and whether the best row is a confident match.</summary>
/// <param name="FromLink">What was typed is a link, so it is never offered or searched as text.</param>
public sealed record CatalogSearchResult(List<AlbumResult> Results, List<string> Errors, bool Confident, bool FromLink = false)
{
    /// <summary>Errors and nothing to show: the same text is worth asking again.</summary>
    public bool Failed => Results.Count == 0 && Errors.Count > 0;
}

/// <summary>The Add box's search, the same in both apps.</summary>
public static class CatalogSearch
{
    /// <summary>The line under the search box; the errors go after it. With a link and no album, they say it all.</summary>
    public static string Status(IReadOnlyList<AlbumResult> results, bool confident, bool fromLink) =>
        results.Count == 0 ? fromLink ? "" : Loc.T("search.none")
        : !confident ? Loc.T("search.no_close")
        : results[0].CanAdd ? Loc.T("search.press_enter") : Loc.T("search.already");

    /// <summary>Null when <paramref name="ct"/> was cancelled because a newer search replaced this one.</summary>
    public static async Task<CatalogSearchResult?> RunAsync(IReadOnlyList<ICatalog> catalogs, AppSettings settings, string raw, CancellationToken ct)
    {
        var errors = new List<string>();
        var found = new List<AlbumMatch>();
        var link = AlbumLink.Parse(raw);
        AlbumMatch? pasted = null;

        async Task AskAllAsync(string q)
        {
            var asks = catalogs.Where(c => c.IsConfigured(settings))
                .Select(c => SafeAsync(c, () => c.SearchAsync(q, settings, ct))).ToList();
            // Answers come back in the catalogs' order, not in the order they arrived.
            foreach (var (matches, error) in await Task.WhenAll(asks))
            {
                if (error != null && !errors.Contains(error)) errors.Add(error);
                found.AddRange((matches ?? []).Where(m => !found.Any(f => f.Service == m.Service && f.Id == m.Id)));
            }
        }

        async Task<(T? Answer, string? Error)> SafeAsync<T>(ICatalog catalog, Func<Task<T>> ask)
        {
            string problem;
            try { return (await ask(), null); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (default, null); }
            catch (OperationCanceledException) { problem = Loc.T("search.timeout"); }
            catch (CatalogException ex) { problem = ex.Message; }
            catch (HttpRequestException ex) { problem = Loc.F("search.network", ex.Message); }
            catch (Exception ex) { problem = Loc.F("search.unexpected", ex.Message); }
            return (default, $"{catalog.Service}: {problem}");
        }

        CatalogSearchResult NoAlbum(string why) => new([], [why], false, FromLink: true);

        if (link == null) raw = QueueView.Clip(raw);
        else
        {
            if (link.Kind == LinkKind.Short) return NoAlbum(Loc.T("link.short"));
            if (link.Kind == LinkKind.NotAnAlbum) return NoAlbum(Loc.T("link.not_album"));
            var catalog = catalogs.FirstOrDefault(c => c.Service == link.Service);
            if (catalog?.IsConfigured(settings) != true) return NoAlbum(Loc.F("link.no_keys", link.Service));

            var (album, error) = await SafeAsync(catalog, () => catalog.AlbumAsync(link.Id, settings, ct));
            if (ct.IsCancellationRequested) return null;
            if (album == null) return NoAlbum(error ?? Loc.F("link.not_found", link.Service));
            pasted = album;
            // From here on it is the album's name that is searched and scored, never the address.
            raw = $"{album.Artists.FirstOrDefault()} {Matcher.CleanTitle(album.Title)}".Trim();
        }

        // Sorted by service (stably), so that among equal scores the first service's rows stay first
        // even when the year retry is what found them.
        List<AlbumResult> Combine() => Matcher.Combine(found.OrderBy(m => m.Service), raw, pasted);

        // A number in a catalog's own title is part of the name; in typed text it is usually the year.
        await AskAllAsync(pasted == null ? Matcher.SearchText(raw) : raw);
        if (ct.IsCancellationRequested) return null;
        var results = Combine();

        // "Prince 1999": the first search left the year out; the number may be the title, so try with it.
        if (Matcher.ShouldRetryWithYear(raw, results))
        {
            await AskAllAsync(raw);
            if (ct.IsCancellationRequested) return null;
            results = Combine();
        }

        return new CatalogSearchResult(results, errors, results.Count > 0 && results[0].Score >= Matcher.ConfidentScore, link != null);
    }
}
