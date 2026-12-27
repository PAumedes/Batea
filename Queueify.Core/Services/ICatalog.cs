using System.Text.Json;
using Queueify.Models;

namespace Queueify.Services;

/// <summary>
/// One music service's album catalog. The settings come with every call, so searches that overlap
/// each keep their own keys and country.
/// </summary>
public interface ICatalog
{
    MusicService Service { get; }

    /// <summary>Whether the settings have this service's keys; without them it isn't asked.</summary>
    bool IsConfigured(AppSettings settings);

    Task<List<AlbumMatch>> SearchAsync(string q, AppSettings settings, CancellationToken ct);

    /// <summary>
    /// The album with this id, which must be a plain token (it goes into the address). Null when the
    /// service doesn't have it in the settings' country.
    /// </summary>
    Task<AlbumMatch?> AlbumAsync(string id, AppSettings settings, CancellationToken ct);
}

/// <summary>
/// An access token together with the keys it was issued for. Swapped as one object: searches with
/// different keys can run at once, and none may see a token next to another's keys.
/// </summary>
internal sealed record CachedToken(string Value, string Keys, DateTime Expires)
{
    public bool ValidFor(string keys) => Keys == keys && DateTime.UtcNow < Expires;
}

/// <summary>
/// Answers come from outside: what reading a wrong one throws becomes a <see cref="CatalogException"/>.
/// </summary>
internal static class CatalogAnswer
{
    public static bool Unreadable(Exception e) => e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException;

    public static CatalogException Error(Exception e) => new(Loc.F("search.unexpected", e.Message));
}

public static class Catalogs
{
    /// <summary>Every service the apps know, in the order their results and errors are listed.</summary>
    public static IReadOnlyList<ICatalog> All(HttpClient http) => [new SpotifyCatalog(http), new TidalCatalog(http)];
}
