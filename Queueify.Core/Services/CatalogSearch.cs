using Queueify.Models;

namespace Queueify.Services;

/// <summary>The merged rows, what went wrong per service, and whether the best row is a confident match.</summary>
public sealed record CatalogSearchResult(List<AlbumResult> Results, List<string> Errors, bool Confident);

/// <summary>The Add box's search, the same in both apps.</summary>
public static class CatalogSearch
{
    /// <summary>Null when <paramref name="ct"/> was cancelled because a newer search replaced this one.</summary>
    public static async Task<CatalogSearchResult?> RunAsync(IReadOnlyList<ICatalog> catalogs, AppSettings settings, string raw, CancellationToken ct)
    {
        var errors = new List<string>();
        var found = new List<AlbumMatch>();

        async Task AskAllAsync(string q)
        {
            var asks = catalogs.Where(c => c.IsConfigured(settings)).Select(c => SafeAsync(c, q)).ToList();
            // Answers come back in the catalogs' order, not in the order they arrived.
            foreach (var (matches, error) in await Task.WhenAll(asks))
            {
                if (error != null && !errors.Contains(error)) errors.Add(error);
                found.AddRange(matches.Where(m => !found.Any(f => f.Service == m.Service && f.Id == m.Id)));
            }
        }

        async Task<(List<AlbumMatch> Matches, string? Error)> SafeAsync(ICatalog catalog, string q)
        {
            string problem;
            try { return (await catalog.SearchAsync(q, settings, ct), null); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return ([], null); }
            catch (OperationCanceledException) { problem = Loc.T("search.timeout"); }
            catch (CatalogException ex) { problem = ex.Message; }
            catch (HttpRequestException ex) { problem = Loc.F("search.network", ex.Message); }
            catch (Exception ex) { problem = Loc.F("search.unexpected", ex.Message); }
            return ([], $"{catalog.Service}: {problem}");
        }

        // Sorted by service (stably), so that among equal scores the first service's rows stay first
        // even when the year retry is what found them.
        List<AlbumResult> Combine() => Matcher.Combine(found.OrderBy(m => m.Service), raw);

        await AskAllAsync(Matcher.SearchText(raw));
        if (ct.IsCancellationRequested) return null;
        var results = Combine();

        // "Prince 1999": the first search left the year out; the number may be the title, so try with it.
        if (Matcher.ShouldRetryWithYear(raw, results))
        {
            await AskAllAsync(raw);
            if (ct.IsCancellationRequested) return null;
            results = Combine();
        }

        return new CatalogSearchResult(results, errors, results.Count > 0 && results[0].Score >= Matcher.ConfidentScore);
    }
}
