using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Queueify.Models;

namespace Queueify.Services;

/// <summary>
/// Tidal Open API v2 (JSON:API) album search using the Client Credentials flow.
/// Search returns album IDs only, so a second request fetches titles, artists and cover art.
/// </summary>
public sealed class TidalCatalog(HttpClient http) : ICatalog
{
    private const string Api = "https://openapi.tidal.com/v2";

    private volatile CachedToken? _token;

    public MusicService Service => MusicService.Tidal;
    public bool IsConfigured(AppSettings settings) => settings.TidalConfigured;

    public async Task<List<AlbumMatch>> SearchAsync(string q, AppSettings s, CancellationToken ct)
    {
        var country = Uri.EscapeDataString(s.CountryCode);
        var query = Uri.EscapeDataString(q.Trim());

        using var search = (await GetJsonAsync(s, $"{Api}/searchResults?filter%5Bquery%5D={query}&countryCode={country}&includeLinkage=albums", ct))!;
        var ids = AlbumIds(search.RootElement).Take(10).ToList();
        if (ids.Count == 0) return [];

        var byId = await AlbumsAsync(s, ids, nullIfMissing: false, ct);
        // Keep Tidal's relevance order; the matcher re-sorts by score afterwards anyway.
        return ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }

    public async Task<AlbumMatch?> AlbumAsync(string id, AppSettings s, CancellationToken ct)
    {
        try
        {
            var album = (await AlbumsAsync(s, [id], nullIfMissing: true, ct)).GetValueOrDefault(id);
            return album?.Title.Length > 0 ? album : null;
        }
        catch (Exception e) when (CatalogAnswer.Unreadable(e)) { throw CatalogAnswer.Error(e); }
    }

    /// <summary>The albums with these ids, by id; the ones Tidal doesn't have are left out.</summary>
    private async Task<Dictionary<string, AlbumMatch>> AlbumsAsync(AppSettings s, IReadOnlyList<string> ids, bool nullIfMissing, CancellationToken ct)
    {
        var country = Uri.EscapeDataString(s.CountryCode);
        var filter = string.Join("&", ids.Select(id => $"filter%5Bid%5D={Uri.EscapeDataString(id)}"));
        using var albums = await GetJsonAsync(s, $"{Api}/albums?countryCode={country}&include=artists,coverArt&{filter}", ct, nullIfMissing);
        if (albums == null) return [];
        var root = albums.RootElement;

        var artistNames = new Dictionary<string, string>();
        var artworkUrls = new Dictionary<string, string>();
        if (root.TryGetProperty("included", out var included))
        {
            foreach (var inc in included.EnumerateArray())
            {
                var id = inc.GetProperty("id").GetString()!;
                var type = inc.GetProperty("type").GetString();
                if (!inc.TryGetProperty("attributes", out var attrs)) continue;
                if (type == "artists" && attrs.TryGetProperty("name", out var name))
                    artistNames[id] = name.GetString() ?? "";
                else if (type == "artworks" && PickArtwork(attrs) is string url)
                    artworkUrls[id] = url;
            }
        }

        var byId = new Dictionary<string, AlbumMatch>();
        foreach (var a in root.GetProperty("data").EnumerateArray())
        {
            var id = a.GetProperty("id").GetString()!;
            var attrs = a.GetProperty("attributes");
            var rels = a.TryGetProperty("relationships", out var r) ? r : default;

            var title = attrs.GetProperty("title").GetString() ?? "";
            if (attrs.TryGetProperty("version", out var v) && v.GetString() is { Length: > 0 } version)
                title += $" ({version})";

            byId[id] = new AlbumMatch
            {
                Service = MusicService.Tidal,
                Id = id,
                Title = title,
                Artists = LinkedIds(rels, "artists").Select(x => artistNames.GetValueOrDefault(x, "")).Where(n => n.Length > 0).ToList(),
                Year = SpotifyCatalog.ParseYear(attrs.TryGetProperty("releaseDate", out var rd) ? rd.GetString() : null),
                AlbumType = attrs.TryGetProperty("albumType", out var t) ? t.GetString() : null,
                CoverUrl = LinkedIds(rels, "coverArt").Select(x => artworkUrls.GetValueOrDefault(x)).FirstOrDefault(u => u != null),
            };
        }
        return byId;
    }

    private static IEnumerable<string> AlbumIds(JsonElement root)
    {
        var data = root.GetProperty("data");
        var result = data.ValueKind == JsonValueKind.Array ? data.EnumerateArray().FirstOrDefault() : data;
        return LinkedIds(result, "albums");
    }

    private static IEnumerable<string> LinkedIds(JsonElement resource, string relationship)
    {
        if (resource.ValueKind != JsonValueKind.Object) return [];
        if (resource.TryGetProperty("relationships", out var rels)) resource = rels;
        if (!resource.TryGetProperty(relationship, out var rel) || !rel.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
            return [];
        return data.EnumerateArray().Select(d => d.GetProperty("id").GetString()!).ToList();
    }

    private static string? PickArtwork(JsonElement attrs)
    {
        if (!attrs.TryGetProperty("files", out var files)) return null;
        string? best = null;
        int bestDiff = int.MaxValue;
        foreach (var f in files.EnumerateArray())
        {
            int w = f.TryGetProperty("meta", out var meta) && meta.TryGetProperty("width", out var wEl) ? wEl.GetInt32() : 320;
            int diff = Math.Abs(w - 320);
            if (diff < bestDiff) { bestDiff = diff; best = f.GetProperty("href").GetString(); }
        }
        return best;
    }

    /// <summary>Null only when <paramref name="nullIfMissing"/> is set and the answer is "not found".</summary>
    private async Task<JsonDocument?> GetJsonAsync(AppSettings s, string url, CancellationToken ct, bool nullIfMissing = false)
    {
        var token = await GetTokenAsync(s, ct);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.api+json"));

        using var res = await http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (nullIfMissing && res.StatusCode == HttpStatusCode.NotFound) return null;
        if (!res.IsSuccessStatusCode)
        {
            if (res.StatusCode == HttpStatusCode.Unauthorized) _token = null;
            bool refused = res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
            throw new CatalogException(res.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => Loc.F("catalog.rate_limited", "Tidal"),
                _ when refused => Loc.T("tidal.refused"),
                _ => Loc.F("catalog.error", "Tidal", (int)res.StatusCode, SpotifyCatalog.Truncate(body)),
            }, keysRejected: refused);
        }
        return JsonDocument.Parse(body);
    }

    private static string KeysOf(AppSettings s) => $"{s.TidalClientId.Trim()}:{s.TidalClientSecret.Trim()}";

    private async Task<string> GetTokenAsync(AppSettings s, CancellationToken ct)
    {
        var keys = KeysOf(s);
        if (_token is { } cached && cached.ValidFor(keys))
            return cached.Value;

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://auth.tidal.com/v1/oauth2/token")
        {
            Content = new FormUrlEncodedContent([new("grant_type", "client_credentials")]),
        };
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(keys));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);

        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            throw new CatalogException(Loc.F("catalog.rejected", "Tidal"), keysRejected: true);
        if (!res.IsSuccessStatusCode)
            throw new CatalogException(res.StatusCode == HttpStatusCode.TooManyRequests
                ? Loc.F("catalog.rate_limited", "Tidal")
                : Loc.F("tidal.signin_error", (int)res.StatusCode));

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var token = doc.RootElement.GetProperty("access_token").GetString()!;
        _token = new CachedToken(token, keys, DateTime.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32() - 60));
        return token;
    }
}
