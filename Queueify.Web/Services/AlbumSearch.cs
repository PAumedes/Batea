using System.Collections.Concurrent;
using Queueify.Models;
using Queueify.Services;

namespace Queueify.Web.Services;

/// <summary>The catalogs that search for one user. The seam tests replace.</summary>
public interface ICatalogs
{
    IReadOnlyList<ICatalog> For(string userId);
}

/// <summary>
/// The real catalogs. Each user keeps their own catalog objects, so a token is reused between their
/// searches but never between users, and the keys are only ever read here on the server.
/// </summary>
public sealed class HttpCatalogs(IHttpClientFactory http) : ICatalogs
{
    public const string ClientName = "catalogs";

    private readonly ConcurrentDictionary<string, IReadOnlyList<ICatalog>> _users = new();

    public IReadOnlyList<ICatalog> For(string userId) =>
        _users.GetOrAdd(userId, _ => Catalogs.All(http.CreateClient(ClientName)));
}

/// <summary>What one search found: the merged rows, what went wrong per service, and whether the best row is a confident match.</summary>
public sealed record SearchOutcome(IReadOnlyList<AlbumResult> Results, IReadOnlyList<string> Errors, bool Confident, bool NeedsKeys = false, bool Throttled = false, bool FromLink = false)
{
    public bool OfferWithoutLink => !FromLink && (NeedsKeys || !Confident);
}

/// <summary>The Add box's search: <see cref="CatalogSearch"/> with the user's catalogs, a few times a minute.</summary>
public sealed class AlbumSearch(ICatalogs catalogs)
{
    // One server IP talks to Spotify and Tidal for everybody, so a user (or a script driving their circuit)
    // gets a fixed number of searches per minute; the rest wait for the window to pass.
    private const int SearchesPerMinute = 30;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Queue<DateTime>> Recent = new();

    private static bool Allowed(string userId)
    {
        var window = Recent.GetOrAdd(userId, _ => new Queue<DateTime>());
        lock (window)
        {
            var now = DateTime.UtcNow;
            while (window.Count > 0 && now - window.Peek() > TimeSpan.FromMinutes(1)) window.Dequeue();
            if (window.Count >= SearchesPerMinute) return false;
            window.Enqueue(now);
            return true;
        }
    }

    /// <summary>Null when <paramref name="ct"/> was cancelled because a newer search replaced this one.</summary>
    public async Task<SearchOutcome?> RunAsync(string raw, string userId, AppSettings settings, CancellationToken ct)
    {
        // A link gets its own answer, which says whose keys it needs.
        var fromLink = AlbumLink.Parse(raw) != null;
        if (!settings.AnyCatalogConfigured && !fromLink)
            return new SearchOutcome([], [], false, NeedsKeys: true);
        if (!Allowed(userId))
            return new SearchOutcome([], [Loc.T("web.add.throttled")], false, Throttled: true, FromLink: fromLink);

        return await CatalogSearch.RunAsync(catalogs.For(userId), settings, raw, ct) is { } found
            ? new SearchOutcome(found.Results, found.Errors, found.Confident,
                NeedsKeys: !settings.AnyCatalogConfigured, FromLink: found.FromLink)
            : null;
    }
}
