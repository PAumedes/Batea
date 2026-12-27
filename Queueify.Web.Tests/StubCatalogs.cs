using Queueify.Models;
using Queueify.Services;

namespace Queueify.Web.Tests;

/// <summary>Both services, configured as the settings say, answered by the test.</summary>
internal static class StubCatalogs
{
    public static IReadOnlyList<ICatalog> For(AppSettings settings, Func<MusicService, string, CancellationToken, Task<List<AlbumMatch>>> search) =>
    [
        new Stub(MusicService.Spotify, settings.SpotifyConfigured, search),
        new Stub(MusicService.Tidal, settings.TidalConfigured, search),
    ];

    private sealed class Stub(MusicService service, bool configured, Func<MusicService, string, CancellationToken, Task<List<AlbumMatch>>> search) : ICatalog
    {
        public MusicService Service => service;
        public bool Configured => configured;
        public Task<List<AlbumMatch>> SearchAsync(string q, CancellationToken ct) => search(service, q, ct);
    }
}
