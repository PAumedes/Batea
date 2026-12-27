using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Queueify.Models;

namespace Queueify.Services;

/// <summary>
/// Spotify Web API album search using the Client Credentials flow (no user login needed).
/// Development Mode caps search at 10 results, which is plenty for "artist + album".
/// </summary>
public sealed class SpotifyCatalog(HttpClient http) : ICatalog
{
    private volatile CachedToken? _token;

    public MusicService Service => MusicService.Spotify;
    public bool IsConfigured(AppSettings settings) => settings.SpotifyConfigured;

    public async Task<List<AlbumMatch>> SearchAsync(string q, AppSettings s, CancellationToken ct)
    {
        var url = $"https://api.spotify.com/v1/search?type=album&limit=10&market={Uri.EscapeDataString(s.CountryCode)}&q={Uri.EscapeDataString(q)}";
        using var res = await GetAsync(s, url, ct);
        await ThrowIfFailedAsync(res, ct);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var matches = new List<AlbumMatch>();
        foreach (var a in doc.RootElement.GetProperty("albums").GetProperty("items").EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object) continue;
            matches.Add(ParseAlbum(a, a.GetProperty("id").GetString()!));
        }
        return matches;
    }

    public async Task<AlbumMatch?> AlbumAsync(string id, AppSettings s, CancellationToken ct)
    {
        try
        {
            using var res = await GetAsync(s, $"https://api.spotify.com/v1/albums/{id}?market={Uri.EscapeDataString(s.CountryCode)}", ct);
            if (res.StatusCode == HttpStatusCode.NotFound) return null;
            // An id of the right shape can still be one that was never issued, which gets a 400.
            if (res.StatusCode == HttpStatusCode.BadRequest && (await res.Content.ReadAsStringAsync(ct)).Contains("base62")) return null;
            await ThrowIfFailedAsync(res, ct);

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var album = ParseAlbum(doc.RootElement, id);
            // A withdrawn album comes back nameless.
            return album.Title.Length > 0 && PlayableThere(doc.RootElement) ? album : null;
        }
        catch (Exception e) when (CatalogAnswer.Unreadable(e)) { throw CatalogAnswer.Error(e); }
    }

    /// <summary>
    /// Asked with a market, an album that can't be played there may still be answered: marked as restricted,
    /// or with none of its tracks playable.
    /// </summary>
    private static bool PlayableThere(JsonElement album)
    {
        if (album.TryGetProperty("restrictions", out var r) && r.TryGetProperty("reason", out var why) && why.GetString() == "market")
            return false;
        if (!album.TryGetProperty("tracks", out var tracks)) return true;
        var items = tracks.GetProperty("items").EnumerateArray().ToList();
        return items.Count == 0 || !items.All(t => t.TryGetProperty("is_playable", out var p) && p.ValueKind == JsonValueKind.False);
    }

    private async Task<HttpResponseMessage> GetAsync(AppSettings s, string url, CancellationToken ct)
    {
        var token = await GetTokenAsync(s, ct);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await http.SendAsync(req, ct);
    }

    private static AlbumMatch ParseAlbum(JsonElement a, string id) => new()
    {
        Service = MusicService.Spotify,
        Id = id,
        Title = a.GetProperty("name").GetString() ?? "",
        Artists = a.GetProperty("artists").EnumerateArray()
            .Select(x => x.GetProperty("name").GetString() ?? "").ToList(),
        Year = ParseYear(a.TryGetProperty("release_date", out var rd) ? rd.GetString() : null),
        AlbumType = a.TryGetProperty("album_type", out var t) ? t.GetString() : null,
        CoverUrl = PickImage(a),
    };

    private static string KeysOf(AppSettings s) => $"{s.SpotifyClientId.Trim()}:{s.SpotifyClientSecret.Trim()}";

    private async Task<string> GetTokenAsync(AppSettings s, CancellationToken ct)
    {
        var keys = KeysOf(s);
        if (_token is { } cached && cached.ValidFor(keys))
            return cached.Value;

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token")
        {
            Content = new FormUrlEncodedContent([new("grant_type", "client_credentials")]),
        };
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(keys));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);

        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            throw new CatalogException(Loc.F("catalog.rejected", "Spotify"), keysRejected: true);
        await ThrowIfFailedAsync(res, ct);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var token = doc.RootElement.GetProperty("access_token").GetString()!;
        _token = new CachedToken(token, keys, DateTime.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32() - 60));
        return token;
    }

    private async Task ThrowIfFailedAsync(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode) return;
        var body = await res.Content.ReadAsStringAsync(ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized) _token = null;

        throw new CatalogException(res.StatusCode switch
        {
            HttpStatusCode.TooManyRequests when body.Contains("QUOTA_EXCEEDED") =>
                Loc.T("spotify.quota"),
            HttpStatusCode.TooManyRequests => Loc.F("catalog.rate_limited", "Spotify"),
            HttpStatusCode.Forbidden =>
                Loc.T("spotify.premium"),
            _ => Loc.F("catalog.error", "Spotify", (int)res.StatusCode, Truncate(body)),
        });
    }

    private static string? PickImage(JsonElement album)
    {
        if (!album.TryGetProperty("images", out var images)) return null;
        string? best = null;
        int bestDiff = int.MaxValue;
        foreach (var img in images.EnumerateArray())
        {
            int w = img.TryGetProperty("width", out var wEl) && wEl.ValueKind == JsonValueKind.Number ? wEl.GetInt32() : 300;
            int diff = Math.Abs(w - 300);
            if (diff < bestDiff) { bestDiff = diff; best = img.GetProperty("url").GetString(); }
        }
        return best;
    }

    internal static int? ParseYear(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), out var y) ? y : null;

    internal static string Truncate(string s) => s.Length <= 200 ? s : s[..200] + "…";
}
