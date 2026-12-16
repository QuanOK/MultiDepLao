using System.Text.Json;

namespace MultiDepLao.Core;

public sealed record UpdateInfo(string Version, string PageUrl);

/// <summary>
/// Logic thuan cho kiem tra ban moi tren GitHub Releases (khong mang, khong I/O).
/// </summary>
public static class UpdateCheck
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    /// <summary>API lay ban phat hanh moi nhat, dung tu chu/kho cua <see cref="AppInfo.SourceUrl"/>.</summary>
    public static readonly string LatestApiUrl = BuildLatestApiUrl(AppInfo.SourceUrl);

    private static string BuildLatestApiUrl(string sourceUrl)
    {
        const string prefix = "https://github.com/";
        var repo = sourceUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? sourceUrl[prefix.Length..].Trim('/')
            : new Uri(sourceUrl).AbsolutePath.Trim('/');
        return $"https://api.github.com/repos/{repo}/releases/latest";
    }

    /// <summary>
    /// Doc chuoi phien ban: "v0.4.8", "0.4.8", "0.4.10", "0.4.8-d1", "0.4.8+abc" (bo phan tu '-' hoac '+'), "1.2" -> 1.2.0.
    /// Rac/rong -> false.
    /// </summary>
    public static bool TryParseVersion(string? s, out Version v)
    {
        v = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        if (t.Length > 0 && (t[0] == 'v' || t[0] == 'V')) t = t[1..];
        int cut = t.IndexOfAny(new[] { '-', '+' });
        if (cut >= 0) t = t[..cut];
        if (t.Length == 0) return false;
        foreach (char c in t)
        {
            if (c != '.' && (c < '0' || c > '9')) return false;
        }
        if (!Version.TryParse(t, out var parsed)) return false;
        int build = parsed.Build < 0 ? 0 : parsed.Build;
        v = parsed.Revision > 0
            ? new Version(parsed.Major, parsed.Minor, build, parsed.Revision)
            : new Version(parsed.Major, parsed.Minor, build);
        return true;
    }

    /// <summary>True chi khi ca hai phien ban hop le va remote &gt; local.</summary>
    public static bool IsNewer(string? remoteTag, string? localVersion) =>
        TryParseVersion(remoteTag, out var remote) &&
        TryParseVersion(localVersion, out var local) &&
        remote > local;

    /// <summary>
    /// Doc JSON tu GitHub releases/latest (tag_name, html_url, draft, prerelease).
    /// Draft / prerelease / thieu tag / tag rac / JSON hong -> null (khong nem).
    /// </summary>
    public static UpdateInfo? ParseLatest(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;

            if (!root.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String) return null;
            var rawTag = tagProp.GetString()?.Trim();
            if (string.IsNullOrEmpty(rawTag)) return null;
            if (!TryParseVersion(rawTag, out _)) return null;

            var version = rawTag[0] is 'v' or 'V' ? rawTag[1..] : rawTag;

            string? rawUrl = null;
            if (root.TryGetProperty("html_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String)
                rawUrl = urlProp.GetString();

            return new UpdateInfo(version, SanitizePageUrl(rawUrl));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Chi chap nhan https bat dau bang AppInfo.ReleasesUrl + "/"; khac -> AppInfo.ReleasesUrl.</summary>
    public static string SanitizePageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return AppInfo.ReleasesUrl;
        var s = url.Trim();
        foreach (char c in s)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return AppInfo.ReleasesUrl;
        }
        var allowedPrefix = AppInfo.ReleasesUrl + "/";
        if (!s.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase)) return AppInfo.ReleasesUrl;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return AppInfo.ReleasesUrl;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return AppInfo.ReleasesUrl;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return AppInfo.ReleasesUrl;
        if (!uri.AbsoluteUri.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase)) return AppInfo.ReleasesUrl;
        return uri.AbsoluteUri;
    }

    /// <summary>True neu chua tung kiem, da &gt;= 24 gio, hoac lastCheck o tuong lai (dong ho bi chinh).</summary>
    public static bool ShouldCheck(DateTime? lastCheckUtc, DateTime nowUtc)
    {
        if (lastCheckUtc is not { } last) return true;
        var diff = nowUtc - last;
        return diff < TimeSpan.Zero || diff >= CheckInterval;
    }
}
