using System.Net;
using System.Text;

namespace MultiDepLao.Core;

/// <summary>
/// Hoi GitHub Releases cong khai de xem co ban moi khong.
/// Chi tao HttpClient khi ham duoc goi (lazy); khi tinh nang tat se khong tao HttpClient hay mo ket noi mang.
/// </summary>
public static class UpdateChecker
{
    public const int MaxBytes = 256 * 1024;
    private static readonly object _lock = new();
    private static HttpClient? _http;

    private static HttpClient GetClient()
    {
        if (_http != null) return _http;
        lock (_lock)
        {
            if (_http != null) return _http;
            var handler = new SocketsHttpHandler
            {
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            };
            var c = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(10),
            };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MultiDepLao");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            _http = c;
            return c;
        }
    }

    /// <summary>
    /// Goi GET toi GitHub releases/latest. Moi loi (mang, HTTP != 200, het gio, vuot 256 KB, JSON, huy) -> null, khong nem.
    /// </summary>
    public static async Task<UpdateInfo?> FetchLatestAsync(CancellationToken ct = default)
    {
        try
        {
            var http = GetClient();
            using var resp = await http.GetAsync(UpdateCheck.LatestApiUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.StatusCode != HttpStatusCode.OK) return null;
            if (resp.Content.Headers.ContentLength is > MaxBytes) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buf = new byte[8192];
            int total = 0;
            while (true)
            {
                int n = await stream.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, MaxBytes - total + 1)), ct).ConfigureAwait(false);
                if (n == 0) break;
                total += n;
                if (total > MaxBytes) return null;
                ms.Write(buf, 0, n);
            }
            var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            return UpdateCheck.ParseLatest(json);
        }
        catch
        {
            return null;
        }
    }
}
