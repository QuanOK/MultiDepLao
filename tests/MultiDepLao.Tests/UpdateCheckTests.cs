using MultiDepLao.Core;

namespace MultiDepLao.Tests;

public sealed class UpdateCheckTests
{
    [Fact]
    public void LatestApiUrl_MatchesSourceRepo()
    {
        Assert.Equal("https://api.github.com/repos/QuanOK/MultiDepLao/releases/latest", UpdateCheck.LatestApiUrl);
        Assert.StartsWith("https://github.com/", AppInfo.SourceUrl);
        var repo = AppInfo.SourceUrl["https://github.com/".Length..].Trim('/');
        Assert.Contains("/repos/" + repo + "/releases/latest", UpdateCheck.LatestApiUrl);
    }

    [Theory]
    [InlineData("v0.4.8", 0, 4, 8)]
    [InlineData("V0.4.8", 0, 4, 8)]
    [InlineData("0.4.8", 0, 4, 8)]
    [InlineData("0.4.10", 0, 4, 10)]
    [InlineData("0.4.8-d1", 0, 4, 8)]
    [InlineData("0.4.8+abc", 0, 4, 8)]
    [InlineData("v0.4.8-rc.1+build.99", 0, 4, 8)]
    [InlineData("1.2", 1, 2, 0)]
    [InlineData(" 1.2-beta ", 1, 2, 0)]
    public void TryParseVersion_ValidInputs(string input, int major, int minor, int build)
    {
        Assert.True(UpdateCheck.TryParseVersion(input, out var v));
        Assert.Equal(new Version(major, minor, build), v);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("abc")]
    [InlineData("1")]
    [InlineData("v1")]
    [InlineData("vv0.4.8")]
    [InlineData("v 0.4.8")]
    [InlineData("-1.2.3")]
    [InlineData("0.4.a")]
    [InlineData("0..8")]
    [InlineData("1.2.3.4.5")]
    public void TryParseVersion_InvalidInputs_ReturnFalse(string? input)
    {
        Assert.False(UpdateCheck.TryParseVersion(input, out _));
    }

    [Theory]
    [InlineData("0.4.9", "0.4.8", true)]
    [InlineData("0.4.10", "0.4.9", true)]
    [InlineData("v0.4.10", "0.4.9", true)]
    [InlineData("v1.0", "0.9.9", true)]
    [InlineData("0.4.9-d1", "0.4.8+abc", true)]
    [InlineData("0.4.8", "0.4.8", false)]
    [InlineData("v0.4.8", "0.4.8", false)]
    [InlineData("0.4.8-d1", "0.4.8+abc", false)]
    [InlineData("1.2", "1.2.0", false)]
    [InlineData("0.4.7", "0.4.8", false)]
    [InlineData("0.4.9", "0.4.10", false)]
    [InlineData(null, "0.4.8", false)]
    [InlineData("0.4.9", null, false)]
    [InlineData("abc", "0.4.8", false)]
    [InlineData("0.4.9", "abc", false)]
    public void IsNewer_Cases(string? remote, string? local, bool expected)
    {
        Assert.Equal(expected, UpdateCheck.IsNewer(remote, local));
    }

    [Fact]
    public void ParseLatest_ValidGitHubReleaseJson()
    {
        const string json = """
            {
              "url": "https://api.github.com/repos/QuanOK/MultiDepLao/releases/123456",
              "html_url": "https://github.com/QuanOK/MultiDepLao/releases/tag/v0.4.9",
              "tag_name": "v0.4.9",
              "name": "Multi DépLào 0.4.9",
              "draft": false,
              "prerelease": false
            }
            """;
        var info = UpdateCheck.ParseLatest(json);
        Assert.NotNull(info);
        Assert.Equal("0.4.9", info!.Version);
        Assert.Equal("https://github.com/QuanOK/MultiDepLao/releases/tag/v0.4.9", info.PageUrl);
    }

    [Fact]
    public void ParseLatest_TagWithoutV_Kept()
    {
        const string json = """{"tag_name":"0.5.0","html_url":"https://github.com/QuanOK/MultiDepLao/releases/tag/0.5.0","draft":false,"prerelease":false}""";
        var info = UpdateCheck.ParseLatest(json);
        Assert.NotNull(info);
        Assert.Equal("0.5.0", info!.Version);
    }

    [Theory]
    [InlineData("""{"tag_name":"v0.4.9","html_url":"https://github.com/QuanOK/MultiDepLao/releases/tag/v0.4.9","draft":true,"prerelease":false}""")]
    [InlineData("""{"tag_name":"v0.4.9","html_url":"https://github.com/QuanOK/MultiDepLao/releases/tag/v0.4.9","draft":false,"prerelease":true}""")]
    [InlineData("""{"html_url":"https://github.com/QuanOK/MultiDepLao/releases/tag/v0.4.9","draft":false,"prerelease":false}""")]
    [InlineData("""{"tag_name":"","draft":false,"prerelease":false}""")]
    [InlineData("""{"tag_name":"not-a-version","draft":false,"prerelease":false}""")]
    [InlineData("{broken json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    public void ParseLatest_IgnoredOrInvalid_ReturnsNull(string json)
    {
        Assert.Null(UpdateCheck.ParseLatest(json));
    }

    [Theory]
    [InlineData("https://evil.example/QuanOK/MultiDepLao/releases/tag/v0.4.9")]
    [InlineData("http://github.com/QuanOK/MultiDepLao/releases/tag/v0.4.9")]
    [InlineData("https://github.com/OtherUser/MultiDepLao/releases/tag/v0.4.9")]
    [InlineData("https://github.com/QuanOK/MultiDepLao/releases-fake/tag/v0.4.9")]
    [InlineData("https://github.com/QuanOK/MultiDepLao/releases/../../../evil")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public void ParseLatest_UntrustedHtmlUrl_FallsBackToReleasesUrl(string badUrl)
    {
        var json = $$"""{"tag_name":"v0.4.9","html_url":"{{badUrl}}","draft":false,"prerelease":false}""";
        var info = UpdateCheck.ParseLatest(json);
        Assert.NotNull(info);
        Assert.Equal("0.4.9", info!.Version);
        Assert.Equal(AppInfo.ReleasesUrl, info.PageUrl);
    }

    [Fact]
    public void ParseLatest_MissingHtmlUrl_FallsBackToReleasesUrl()
    {
        const string json = """{"tag_name":"v0.4.9","draft":false,"prerelease":false}""";
        var info = UpdateCheck.ParseLatest(json);
        Assert.NotNull(info);
        Assert.Equal(AppInfo.ReleasesUrl, info!.PageUrl);
    }

    [Fact]
    public void ShouldCheck_IntervalsAndClockSkew()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(UpdateCheck.ShouldCheck(null, now));
        Assert.False(UpdateCheck.ShouldCheck(now, now));
        Assert.False(UpdateCheck.ShouldCheck(now.AddHours(-23), now));
        Assert.True(UpdateCheck.ShouldCheck(now.AddHours(-24), now));
        Assert.True(UpdateCheck.ShouldCheck(now.AddHours(-25), now));
        Assert.True(UpdateCheck.ShouldCheck(now.AddMinutes(5), now));
    }

    [Fact]
    public void OldConfigWithoutUpdateFields_LoadsWithCheckUpdatesFalse()
    {
        using var t = new TempRoot();
        Directory.CreateDirectory(t.Paths.Root);
        File.WriteAllText(t.Paths.ConfigFile, """{"accounts":[],"theme":"dark","language":"vi"}""");
        var cfg = new ConfigStore(t.Paths).Load();
        Assert.False(cfg.CheckUpdates);
        Assert.Null(cfg.UpdateLastCheckUtc);
        Assert.Null(cfg.UpdateDismissedVersion);
    }

    [Fact]
    public void ProfileStore_UpdateSettings_PersistThroughLock()
    {
        using var t = new TempRoot();
        var store = new ConfigStore(t.Paths);
        var profiles = new ProfileStore(t.Paths, store, _ => false);
        Assert.False(profiles.Config.CheckUpdates);

        var ts = new DateTime(2026, 12, 16, 8, 30, 0, DateTimeKind.Utc);
        profiles.SetCheckUpdates(true);
        profiles.SetUpdateLastCheckUtc(ts);
        profiles.SetUpdateDismissedVersion("0.4.9");

        var reloaded = store.Load();
        Assert.True(reloaded.CheckUpdates);
        Assert.Equal(ts, reloaded.UpdateLastCheckUtc);
        Assert.Equal("0.4.9", reloaded.UpdateDismissedVersion);
    }
}
