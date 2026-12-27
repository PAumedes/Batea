using Queueify.Models;
using Queueify.Services;

namespace Queueify.Web.Tests;

/// <summary>Both services, configured as the search's settings say, answered by the test.</summary>
internal static class StubCatalogs
{
    public static IReadOnlyList<ICatalog> With(Func<MusicService, string, CancellationToken, Task<List<AlbumMatch>>> search,
        Func<MusicService, string, AlbumMatch?>? album = null) =>
        [new Stub(MusicService.Spotify, search, album), new Stub(MusicService.Tidal, search, album)];

    private sealed class Stub(MusicService service, Func<MusicService, string, CancellationToken, Task<List<AlbumMatch>>> search,
        Func<MusicService, string, AlbumMatch?>? album) : ICatalog
    {
        public MusicService Service => service;
        public bool IsConfigured(AppSettings settings) => service == MusicService.Spotify ? settings.SpotifyConfigured : settings.TidalConfigured;
        public Task<List<AlbumMatch>> SearchAsync(string q, AppSettings settings, CancellationToken ct) => search(service, q, ct);
        public Task<AlbumMatch?> AlbumAsync(string id, AppSettings settings, CancellationToken ct) => Task.FromResult(album?.Invoke(service, id));
    }
}
