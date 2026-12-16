using System.Text.RegularExpressions;

namespace MultiDepLao.Core;

/// <summary>Loai muc co the don (chi nhung thu CUA app). Moi loai co quy tac rieng trong <see cref="StorageCleanupPolicy"/>.</summary>
public enum CleanupKind
{
    /// <summary>profiles\acc-NN khong con trong cau hinh.</summary>
    OrphanProfile,
    /// <summary>web\EBWebView\acc-NN cua tai khoan Web khong con trong cau hinh.</summary>
    OrphanWeb,
    /// <summary>zalo-nocap\Zalo-x.y.z khong phai ban moi nhat.</summary>
    OldNoCap,
    /// <summary>zalo-cap\id cua tai khoan khong giu quyen chup.</summary>
    CapCopy,
    /// <summary>logs\app.N.log (N>=1, da xoay vong) va logs\crash-*.txt.</summary>
    OldLog,
    /// <summary>.mz-trash-&lt;guid&gt; con sot sau mot lan xoa do (da doi ten khoi ten hop le) duoi profiles/EBWebView/zalo-nocap/zalo-cap.</summary>
    Trash,
}

/// <summary>Trang thai luc xet (nguoi goi cung cap; policy khong cham he thong tru khi duoc hoi qua cac ham nay).</summary>
public sealed class StorageContext
{
    public required AppPaths Paths { get; init; }
    /// <summary>Id tai khoan hien co trong cau hinh (moi loai).</summary>
    public required IReadOnlyCollection<string> ConfigIds { get; init; }
    public string? CaptureOwnerId { get; init; }
    /// <summary>InstanceManager coi id dang chay (Starting/Running/Stopping).</summary>
    public Func<string, bool> IsRunning { get; init; } = _ => false;
    /// <summary>Co bat ky instance Zalo nao dang chay (chan don ban sao nocap vi chua xac dinh duoc ban nao dang dung).</summary>
    public Func<bool> AnyRunning { get; init; } = () => false;
    /// <summary>PID con song? (doc mz.pid).</summary>
    public Func<int, bool> IsPidAlive { get; init; } = _ => false;
    /// <summary>ZaloUpdateWatcher dang chep ban sao nocap moi (chan moi viec don nocap).</summary>
    public Func<bool> NoCapBusy { get; init; } = () => false;
}

public sealed record CleanupCandidate(CleanupKind Kind, string Path, string Name);

/// <summary>
/// Allowlist don dep: MOI duong dan xoa phai qua <see cref="IsAllowed"/> (xet lai ngay truoc khi xoa).
/// Chi cho xoa muc nam NGAY duoi thu muc loai tuong ung, dung dinh dang ten do app tao, khong phai reparse point.
/// </summary>
public static class StorageCleanupPolicy
{
    private static readonly Regex AppIdRx = new(@"^acc-\d{2,3}$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex RotatedLogRx = new(@"^app\.[1-9]\d{0,2}\.log$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex CrashRx = new(@"^crash-\d{8}-\d{6}\.txt$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool IsAppGeneratedId(string? id) => id != null && AppIdRx.IsMatch(id) && AppPaths.IsValidId(id);

    public static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }   // khong doc duoc -> coi nhu khong an toan
    }

    private static bool InConfig(StorageContext c, string id) => c.ConfigIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    private static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    /// <summary>true neu <paramref name="path"/> nam NGAY duoi <paramref name="parent"/> (so sanh duong dan day du da chuan hoa, khong phan biet hoa thuong).</summary>
    public static bool IsDirectChild(string path, string parent) =>
        string.Equals(Path.GetDirectoryName(Norm(path)), Norm(parent), StringComparison.OrdinalIgnoreCase);

    public const string TrashPrefix = ".mz-trash-";
    private static readonly Regex TrashRx = new(@"^\.mz-trash-[0-9a-f]{32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string NewTrashName() => TrashPrefix + Guid.NewGuid().ToString("N");

    /// <summary>
    /// true neu moi thanh phan tu ngay duoi <paramref name="root"/> xuong toi <paramref name="full"/> (gom ca full) ton tai va KHONG la reparse point.
    /// To tien phia tren root khong tinh (portable dat trong thu muc lien ket van hop le).
    /// </summary>
    public static bool ChainClean(string root, string full)
    {
        try
        {
            var r = Norm(root);
            var rel = Path.GetRelativePath(r, Norm(full));
            if (rel == ".") return true;   // chinh Root: khong xet (to tien phia tren cung khong)
            if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return false;
            var cur = r;
            foreach (var part in rel.Split('\\', '/'))
            {
                if (part.Length == 0) continue;
                cur = Path.Combine(cur, part);
                if (!File.Exists(cur) && !Directory.Exists(cur)) return false;
                if (IsReparsePoint(cur)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    private static bool ProfileInUse(StorageContext c, string id)
    {
        if (c.IsRunning(id)) return true;
        string pidFile, profDir;
        try { pidFile = c.Paths.PidFile(id); profDir = c.Paths.ProfileDir(id); } catch { return true; }
        if (Directory.Exists(profDir))
        {
            if (IsReparsePoint(profDir)) return true;   // khong doc xuyen lien ket
            if (File.Exists(Path.Combine(profDir, "AppData", "Roaming", "ZaloData", "lockfile"))) return true;   // chi kiem ton tai
        }
        if (!File.Exists(pidFile)) return false;
        if (IsReparsePoint(pidFile)) return true;
        var rec = PidRecord.TryRead(pidFile);
        return rec == null || c.IsPidAlive(rec.Pid);   // mz.pid hong -> khong dam chac, giu lai
    }

    private static bool NoCapDirComplete(string dir) =>
        !IsReparsePoint(dir)
        && File.Exists(Path.Combine(dir, "Zalo.exe"))
        && File.Exists(Path.Combine(dir, ZaloInstall.CompleteMarker))
        && !File.Exists(Path.Combine(dir, ZaloInstall.CopyingMarker));

    /// <summary>Phien ban cao nhat cua ban sao nocap HOAN CHINH (cung dieu kien voi ZaloInstall, ngoai viec tu nhan ban cu); null neu khong co.</summary>
    public static Version? NewestValidNoCap(string root)
    {
        try
        {
            Version? best = null;
            foreach (var d in Directory.EnumerateDirectories(root))
            {
                var v = ZaloInstall.ParseVersion(Path.GetFileName(d));
                if (v == null || !NoCapDirComplete(d)) continue;
                if (best == null || v > best) best = v;
            }
            return best;
        }
        catch { return null; }
    }

    private static bool AnyNoCapCopying(string root)
    {
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root))
                if (File.Exists(Path.Combine(d, ZaloInstall.CopyingMarker))) return true;
            return false;
        }
        catch { return true; }
    }

    /// <summary>Kiem tra allowlist. <paramref name="reason"/> chi la ma ngan (log/test), khong chua noi dung nguoi dung.</summary>
    public static bool IsAllowed(StorageContext c, CleanupKind kind, string path, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) { reason = "empty"; return false; }
        string full;
        try { full = Norm(path); } catch { reason = "badpath"; return false; }
        // chong ".." : tu choi ngay ca khi sau chuan hoa van nam trong goc
        if (path.Split('\\', '/').Contains("..")) { reason = "dotdot"; return false; }
        var root = Norm(c.Paths.Root);
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) { reason = "root"; return false; }
        if (!AppPaths.IsUnder(full, root)) { reason = "outside"; return false; }
        string name = Path.GetFileName(full);

        string parent; bool wantDir = true;
        switch (kind)
        {
            case CleanupKind.OrphanProfile: parent = c.Paths.ProfilesRoot; break;
            case CleanupKind.OrphanWeb: parent = Path.Combine(c.Paths.WebDataDir, "EBWebView"); break;
            case CleanupKind.OldNoCap: parent = c.Paths.NoCapRoot; break;
            case CleanupKind.CapCopy: parent = c.Paths.CapRoot; break;
            case CleanupKind.OldLog: parent = c.Paths.LogsDir; wantDir = false; break;
            case CleanupKind.Trash:
                parent = TrashParents(c.Paths).FirstOrDefault(p => IsDirectChild(full, p)) ?? "";
                if (parent.Length == 0) { reason = "notdirect"; return false; }
                break;
            default: reason = "kind"; return false;
        }
        if (!IsDirectChild(full, parent)) { reason = "notdirect"; return false; }
        if (!AppPaths.IsUnder(parent, root)) { reason = "outside"; return false; }

        bool exists = wantDir ? Directory.Exists(full) : File.Exists(full);
        if (!exists) { reason = "missing"; return false; }
        if (IsReparsePoint(full)) { reason = "reparse"; return false; }
        if (!ChainClean(root, full)) { reason = "reparse"; return false; }   // junction o thanh phan trung gian

        switch (kind)
        {
            case CleanupKind.OrphanProfile:
                if (!IsAppGeneratedId(name)) { reason = "badid"; return false; }
                if (InConfig(c, name)) { reason = "inconfig"; return false; }
                if (ProfileInUse(c, name)) { reason = "running"; return false; }
                return true;
            case CleanupKind.OrphanWeb:
                if (!IsAppGeneratedId(name)) { reason = "badid"; return false; }
                if (InConfig(c, name)) { reason = "inconfig"; return false; }
                return true;
            case CleanupKind.OldNoCap:
                {
                    var v = ZaloInstall.ParseVersion(name);
                    if (v == null) { reason = "badname"; return false; }
                    if (c.AnyRunning() || c.NoCapBusy()) { reason = "running"; return false; }
                    if (AnyNoCapCopying(c.Paths.NoCapRoot)) { reason = "copying"; return false; }
                    var newest = NewestValidNoCap(c.Paths.NoCapRoot);
                    if (newest == null || v >= newest) { reason = "newest"; return false; }
                    return true;
                }
            case CleanupKind.Trash:
                if (!TrashRx.IsMatch(name)) { reason = "badname"; return false; }
                return true;
            case CleanupKind.CapCopy:
                if (!AppPaths.IsValidId(name)) { reason = "badid"; return false; }
                if (string.Equals(name, c.CaptureOwnerId, StringComparison.OrdinalIgnoreCase)) { reason = "owner"; return false; }
                if (ProfileInUse(c, name)) { reason = "running"; return false; }
                return true;
            case CleanupKind.OldLog:
                if (!RotatedLogRx.IsMatch(name) && !CrashRx.IsMatch(name)) { reason = "badname"; return false; }
                return true;
        }
        reason = "kind"; return false;
    }

    public static IReadOnlyList<string> TrashParents(AppPaths p) =>
        new[] { p.ProfilesRoot, Path.Combine(p.WebDataDir, "EBWebView"), p.NoCapRoot, p.CapRoot };

    /// <summary>Liet ke ung vien (chi doc, chua tinh dung luong). Moi ung vien da qua <see cref="IsAllowed"/>.</summary>
    public static IReadOnlyList<CleanupCandidate> Find(StorageContext c)
    {
        var list = new List<CleanupCandidate>();
        void Scan(CleanupKind kind, string dir, bool dirs)
        {
            IEnumerable<string> items;
            try
            {
                if (!Directory.Exists(dir)) return;
                items = (dirs ? Directory.EnumerateDirectories(dir) : Directory.EnumerateFiles(dir)).ToList();
            }
            catch { return; }
            foreach (var p in items.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                if (IsAllowed(c, kind, p, out _)) list.Add(new CleanupCandidate(kind, Norm(p), Path.GetFileName(p)));
        }
        Scan(CleanupKind.OrphanProfile, c.Paths.ProfilesRoot, true);
        Scan(CleanupKind.OrphanWeb, Path.Combine(c.Paths.WebDataDir, "EBWebView"), true);
        Scan(CleanupKind.OldNoCap, c.Paths.NoCapRoot, true);
        Scan(CleanupKind.CapCopy, c.Paths.CapRoot, true);
        Scan(CleanupKind.OldLog, c.Paths.LogsDir, false);
        foreach (var tp in TrashParents(c.Paths)) Scan(CleanupKind.Trash, tp, true);
        return list;
    }
}
