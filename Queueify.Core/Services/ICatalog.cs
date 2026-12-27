using Queueify.Models;

namespace Queueify.Services;

/// <summary>One music service's album catalog, searched with the keys in the user's settings.</summary>
public interface ICatalog
{
    MusicService Service { get; }

    /// <summary>Whether the settings have this service's keys; without them it isn't asked.</summary>
    bool Configured { get; }

    Task<List<AlbumMatch>> SearchAsync(string q, CancellationToken ct);
}

public static class Catalogs
{
    /// <summary>Every service the apps know, in the order their results and errors are listed.</summary>
    public static IReadOnlyList<ICatalog> All(HttpClient http, Func<AppSettings> settings) =>
        [new SpotifyCatalog(http, settings), new TidalCatalog(http, settings)];
}
