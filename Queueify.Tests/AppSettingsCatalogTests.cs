using Queueify.Models;
using Queueify.Services;

namespace Queueify.Tests;

public class AppSettingsCatalogTests
{
    [Theory]
    [InlineData("", "", false)]
    [InlineData("i", "", true)]
    [InlineData("", "i", true)]
    [InlineData("i", "i", true)]
    public void Any_catalog_is_configured_when_one_service_has_both_keys(string spotify, string tidal, bool any)
    {
        var s = new AppSettings
        {
            SpotifyClientId = spotify, SpotifyClientSecret = spotify,
            TidalClientId = tidal, TidalClientSecret = tidal,
        };

        Assert.Equal(any, s.AnyCatalogConfigured);
    }

    [Fact]
    public void It_is_not_written_to_the_settings_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "queueify-tests", Guid.NewGuid().ToString("N") + ".json");
        try
        {
            AppData.SaveSettings(new AppSettings(), path);

            Assert.DoesNotContain("AnyCatalogConfigured", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }
}
