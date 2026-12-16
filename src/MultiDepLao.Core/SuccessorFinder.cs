using System.Collections.Concurrent;

namespace MultiDepLao.Core;

/// <summary>
/// Tim tien trinh Zalo GOC "ke nhiem" giu profile cua mot tai khoan khi PID trong mz.pid da chet (Zalo tu chay lai, B1)
/// hoac khi con ban mo coi (B2). Chi doc/so khop, KHONG tat gi. Ung vien hop le khi dong thoi:
/// (a) exe duoi ban sao cua ta (zalo-nocap hoac zalo-cap\id) va chu ky Authenticode VNG;
/// (b) la goc (dong lenh khong co --type=, doc duoc dong lenh);
/// (c) co tien trinh con mang --user-data-dir nam duoi profiles\id.
/// Nhieu ung vien -> chon CreatedUtc lon nhat.
/// </summary>
public sealed class SuccessorFinder
{
    private readonly AppPaths _paths;
    private readonly IProcessProbe _probe;
    private readonly string _exeName;
    private readonly Func<string, bool> _signatureOk;
    private readonly ConcurrentDictionary<string, (DateTime Write, bool Ok)> _sigCache = new(StringComparer.OrdinalIgnoreCase);

    public SuccessorFinder(AppPaths paths, IProcessProbe probe, Func<string, bool>? signatureOk = null, string exeName = "Zalo.exe")
    {
        _paths = paths; _probe = probe; _exeName = exeName;
        _signatureOk = signatureOk ?? (f => Authenticode.VerifySigned(f, s => Authenticode.SubjectOrgContains(s, Authenticode.ZaloSignerOrg)));
    }

    /// <summary>Liet ke Zalo.exe duoi ban sao cua ta (chi nhung cai nay moi bi doc dong lenh).</summary>
    public IReadOnlyList<ProcessInfo> Snapshot()
    {
        try { return _probe.ListByName(_exeName, p => AppPaths.IsUnder(p, _paths.NoCapRoot) || AppPaths.IsUnder(p, _paths.CapRoot)); }
        catch { return Array.Empty<ProcessInfo>(); }
    }

    public ProcessInfo? Find(string id, int excludePid = 0) => Find(id, Snapshot(), excludePid);

    public ProcessInfo? Find(string id, IReadOnlyList<ProcessInfo> all, int excludePid = 0)
    {
        string profile, cap;
        try { profile = _paths.ProfileDir(id); cap = _paths.CapDir(id); }
        catch (ArgumentException) { return null; }

        ProcessInfo? best = null;
        foreach (var c in all)
        {
            if (c.Pid == excludePid || c.Pid <= 0) continue;
            if (!string.Equals(c.Name, _exeName, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.IsNullOrEmpty(c.ExePath)) continue;
            if (!(Safe(() => AppPaths.IsUnder(c.ExePath, _paths.NoCapRoot)) || Safe(() => AppPaths.IsUnder(c.ExePath, cap)))) continue;
            if (c.CommandLine == null || c.CommandLine.Contains("--type=", StringComparison.Ordinal)) continue;
            if (!HasProfileChild(c, all, profile)) continue;
            if (!SignatureOk(c.ExePath)) continue;
            if (best == null || c.CreatedUtc > best.CreatedUtc) best = c;
        }
        return best;
    }

    private static bool Safe(Func<bool> f) { try { return f(); } catch { return false; } }

    private bool SignatureOk(string exe)
    {
        DateTime w; try { w = File.GetLastWriteTimeUtc(exe); } catch { w = default; }
        if (_sigCache.TryGetValue(exe, out var c) && c.Write == w) return c.Ok;
        bool ok; try { ok = _signatureOk(exe); } catch { ok = false; }
        _sigCache[exe] = (w, ok);
        return ok;
    }

    private static bool HasProfileChild(ProcessInfo parent, IReadOnlyList<ProcessInfo> all, string profileDir)
    {
        foreach (var ch in all)
        {
            if (ch.ParentPid != parent.Pid || ch.Pid == parent.Pid || ch.CommandLine == null) continue;
            var dir = UserDataDir(ch.CommandLine);
            if (dir != null && Safe(() => AppPaths.IsUnder(dir, profileDir))) return true;
        }
        return false;
    }

    /// <summary>Gia tri --user-data-dir (co/khong dau ngoac kep), null neu khong co.</summary>
    public static string? UserDataDir(string commandLine)
    {
        const string key = "--user-data-dir=";
        int i = commandLine.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        i += key.Length;
        if (i >= commandLine.Length) return null;
        string v;
        if (commandLine[i] == '"')
        {
            int j = commandLine.IndexOf('"', i + 1);
            v = j < 0 ? commandLine[(i + 1)..] : commandLine[(i + 1)..j];
        }
        else
        {
            int j = commandLine.IndexOf(' ', i);
            v = j < 0 ? commandLine[i..] : commandLine[i..j];
        }
        return v.Length == 0 ? null : v;
    }
}
