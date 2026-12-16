namespace MultiDepLao.Core;

public enum StorageGroup { Account, WebShared, NoCap, Cap, Logs, Avatars, Leftover, Other }

/// <summary>Mot dong dung luong. Id chi co voi nhom Account (de lay ten hien thi).</summary>
public sealed record StorageRow(StorageGroup Group, string Label, string? Id, long Bytes, bool IsWeb = false);

public sealed record StorageAccount(string Id, string Name, bool IsWeb);

public sealed record SizedCandidate(CleanupCandidate Item, long Bytes);

public sealed record StorageReport(IReadOnlyList<StorageRow> Rows, IReadOnlyList<SizedCandidate> Cleanup, long TotalBytes, long? FreeBytes);

public sealed record CleanupResult(bool Ok, long FreedBytes, int Failed, string? Reason);

/// <summary>
/// Tinh dung luong (CHI DOC) va xoa muc don duoc. Moi buoc duyet thu cong va KHONG di vao reparse point (junction/symlink).
/// </summary>
public static class StorageScanner
{
    /// <summary>"1,5 GB" kieu: 1 chu so thap phan tu MB tro len, dung dau cham (Invariant).</summary>
    public static string FormatBytes(long b)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = Math.Max(0, b); int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return (i < 1 ? v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                      : v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)) + " " + u[i];
    }

    private static readonly EnumerationOptions All = new()
    {
        AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = false, ReturnSpecialDirectories = false,
    };

    private static bool IsLink(FileSystemInfo i) => (i.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>Tong dung luong file duoi <paramref name="path"/> (file don = chinh no). Bo qua loi doc va reparse point. Khong co -> 0.</summary>
    public static long SizeOf(string path, CancellationToken ct = default)
    {
        try
        {
            if (File.Exists(path)) { var f = new FileInfo(path); return IsLink(f) ? 0 : f.Length; }
            if (!Directory.Exists(path)) return 0;
            var root = new DirectoryInfo(path);
            if (IsLink(root)) return 0;
            long total = 0;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var d = stack.Pop();
                IEnumerable<FileSystemInfo> items;
                try { items = d.EnumerateFileSystemInfos("*", All).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                foreach (var i in items)
                {
                    try
                    {
                        if (IsLink(i)) continue;
                        if (i is DirectoryInfo sub) stack.Push(sub);
                        else if (i is FileInfo fi) total += fi.Length;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            return total;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Kich thuoc tung thu muc con truc tiep (ten -> byte) + tong file le truc tiep. Reparse point bo qua.</summary>
    public static (Dictionary<string, long> Children, long LooseFiles) ChildSizes(string dir, CancellationToken ct = default, Func<string, bool>? include = null)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long loose = 0;
        try
        {
            if (!Directory.Exists(dir)) return (map, 0);
            var self = new DirectoryInfo(dir);
            if (IsLink(self)) return (map, 0);   // thu muc loai la lien ket -> khong di vao
            foreach (var i in self.EnumerateFileSystemInfos("*", All).ToList())
            {
                ct.ThrowIfCancellationRequested();
                if (IsLink(i)) continue;
                if (i is DirectoryInfo) { if (include == null || include(i.Name)) map[i.Name] = SizeOf(i.FullName, ct); }
                else if (i is FileInfo fi) loose += fi.Length;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (map, loose);
    }

    /// <summary>Dung luong con trong cua o dia chua <paramref name="path"/>; null neu khong doc duoc.</summary>
    public static long? FreeSpace(string path)
    {
        try
        {
            var r = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(r) ? null : new DriveInfo(r).AvailableFreeSpace;
        }
        catch { return null; }
    }

    /// <summary>Quet toan bo goc du lieu (chi doc). <paramref name="onRow"/> goi khi moi dong xong (co the tu thread nen).</summary>
    public static StorageReport Scan(StorageContext ctx, IReadOnlyList<StorageAccount> accounts, Action<StorageRow>? onRow = null, CancellationToken ct = default)
    {
        var rows = new List<StorageRow>();
        void Add(StorageRow r) { rows.Add(r); onRow?.Invoke(r); }
        var p = ctx.Paths;
        // thu muc loai (hoac to tien trung gian duoi goc) la lien ket -> khong quet (dung luong 0)
        bool Ok(string d) => !Directory.Exists(d) || StorageCleanupPolicy.ChainClean(p.Root, d);
        (Dictionary<string, long> Map, long Loose) Kids(string d, Func<string, bool>? inc = null) =>
            Ok(d) ? ChildSizes(d, ct, inc) : (new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), 0L);
        long SizeG(string d) => Ok(d) ? SizeOf(d, ct) : 0;

        // Moi cay duoc duyet DUNG MOT LAN: cac ban do kich thuoc con dung lai cho ung vien don
        var ebRoot = Path.Combine(p.WebDataDir, "EBWebView");
        var (prof, profLoose) = Kids(p.ProfilesRoot);
        var (eb, ebLoose) = Kids(ebRoot);
        var (webOther, webLoose) = Kids(p.WebDataDir, n => !n.Equals("EBWebView", StringComparison.OrdinalIgnoreCase));
        var (nc, ncLoose) = Kids(p.NoCapRoot);
        var (cp, cpLoose) = Kids(p.CapRoot);

        var sized = new List<SizedCandidate>();
        foreach (var c in StorageCleanupPolicy.Find(ctx))
        {
            ct.ThrowIfCancellationRequested();
            var par = Path.GetDirectoryName(c.Path) ?? "";
            Dictionary<string, long>? map = null;
            if (c.Kind == CleanupKind.OldLog) { sized.Add(new SizedCandidate(c, SizeOf(c.Path, ct))); continue; }
            if (Same(par, p.ProfilesRoot)) map = prof;
            else if (Same(par, ebRoot)) map = eb;
            else if (Same(par, p.NoCapRoot)) map = nc;
            else if (Same(par, p.CapRoot)) map = cp;
            long b = 0; map?.TryGetValue(c.Name, out b);
            sized.Add(new SizedCandidate(c, b));
        }
        long Orphans(CleanupKind k) => sized.Where(s => s.Item.Kind == k).Sum(s => s.Bytes);
        long TrashIn(string parent) => sized.Where(s => s.Item.Kind == CleanupKind.Trash && Same(Path.GetDirectoryName(s.Item.Path) ?? "", parent)).Sum(s => s.Bytes);

        // profiles\<id>: tai khoan Pc theo cau hinh; muc con lai thuoc "con sot" hoac "khac"
        long other = profLoose;
        var orphanProfNames = sized.Where(s => s.Item.Kind == CleanupKind.OrphanProfile
            || (s.Item.Kind == CleanupKind.Trash && Same(Path.GetDirectoryName(s.Item.Path) ?? "", p.ProfilesRoot))).Select(s => s.Item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var a in accounts.Where(a => !a.IsWeb))
        {
            prof.TryGetValue(a.Id, out var b);
            prof.Remove(a.Id);
            Add(new StorageRow(StorageGroup.Account, a.Name, a.Id, b));
        }
        foreach (var (n, b) in prof) if (!orphanProfNames.Contains(n)) other += b;

        // web\EBWebView\<id>
        long webTotal = eb.Values.Sum() + ebLoose + webOther.Values.Sum() + webLoose;
        long ebAccounts = 0;
        foreach (var a in accounts.Where(a => a.IsWeb))
        {
            eb.TryGetValue(a.Id, out var b);
            ebAccounts += b;
            Add(new StorageRow(StorageGroup.Account, a.Name, a.Id, b, true));
        }
        long webShared = Math.Max(0, webTotal - ebAccounts - Orphans(CleanupKind.OrphanWeb) - TrashIn(ebRoot));
        Add(new StorageRow(StorageGroup.WebShared, "", null, webShared));

        Add(new StorageRow(StorageGroup.NoCap, "", null, nc.Values.Sum() + ncLoose));
        Add(new StorageRow(StorageGroup.Cap, "", null, cp.Values.Sum() + cpLoose));
        Add(new StorageRow(StorageGroup.Logs, "", null, SizeG(p.LogsDir)));
        Add(new StorageRow(StorageGroup.Avatars, "", null, SizeG(p.AvatarsDir)));

        long leftover = Orphans(CleanupKind.OrphanProfile) + Orphans(CleanupKind.OrphanWeb) + TrashIn(p.ProfilesRoot) + TrashIn(ebRoot);
        Add(new StorageRow(StorageGroup.Leftover, "", null, leftover));

        // phan con lai cua goc: thu muc/tep khac (tmp, config...) -> "khac" (chi do cac thu muc KHONG nam trong danh sach da biet)
        var known = new[] { "profiles", "web", "zalo-nocap", "zalo-cap", "logs", "avatars" };
        var (rootKids, rootLoose) = Kids(p.Root, n => !known.Contains(n, StringComparer.OrdinalIgnoreCase));
        other += rootLoose + rootKids.Values.Sum();
        Add(new StorageRow(StorageGroup.Other, "", null, other));

        long total = rows.Sum(r => r.Bytes);
        return new StorageReport(rows, sized, total, FreeSpace(p.Root));
    }

    // ------------------------------------------------------------ xoa

    /// <summary>
    /// Xoa mot muc don duoc. Xet lai allowlist ngay truoc khi xoa; tu choi (Ok=false) neu khong con hop le.
    /// Duyet THU CONG, khong dung Directory.Delete(recursive): gap reparse point ben trong thi chi go chinh lien ket
    /// (RemoveDirectory/DeleteFile tren link khong cham dich), khong bao gio di vao dich.
    /// </summary>
    public static CleanupResult Delete(StorageContext ctx, CleanupCandidate c, ILog? log = null)
    {
        // Kiem allowlist TRUOC moi thao tac duyet dia (khong duyet cay ngoai goc/qua junction roi moi tu choi), roi doi ten NGAY
        // (khong co thao tac nao chen giua kiem va doi ten); kich thuoc do tren ban da doi ten.
        if (!StorageCleanupPolicy.IsAllowed(ctx, c.Kind, c.Path, out var reason))
        {
            log?.Warn($"storage: tu choi don {c.Kind} ({reason})");
            return new CleanupResult(false, 0, 0, reason);
        }
        long size = 0;
        int failed = 0;
        string target = c.Path;
        try
        {
            if (c.Kind == CleanupKind.OldLog)
            {
                try { size = new FileInfo(c.Path).Length; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (!ClearReadOnlyFile(c.Path)) failed++;
                else File.Delete(c.Path);
            }
            else
            {
                if (c.Kind != CleanupKind.Trash)
                {
                    // Doi ten sang .mz-trash-<guid> (cung thu muc cha) TRUOC khi xoa: xoa do khong the de lai ban sao/profile "hop le gia".
                    // Doi ten that bai (dang bi khoa/dang dung) -> khong xoa gi.
                    var norm = Path.GetFullPath(c.Path).TrimEnd('\\', '/');
                    var trash = Path.Combine(Path.GetDirectoryName(norm)!, StorageCleanupPolicy.NewTrashName());
                    try { Directory.Move(norm, trash); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        log?.Warn($"storage: khong doi ten duoc {c.Kind} (dang dung)");
                        return new CleanupResult(false, 0, 0, "inuse");
                    }
                    target = trash;
                    if (!StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.Trash, target, out _)) return new CleanupResult(false, 0, 0, "inuse");
                }
                size = SizeOf(target);
                DeleteTree(new DirectoryInfo(target), ref failed);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; }
        bool gone = !File.Exists(target) && !Directory.Exists(target);
        long freed = gone ? size : Math.Max(0, size - SizeOf(target));
        log?.Info($"storage: don {c.Kind} {c.Name}: {(gone ? "xong" : "con sot " + failed + " loi")}, giai phong {freed} byte");
        return new CleanupResult(gone, freed, failed, gone ? null : "partial");
    }

    // ---- thuoc tinh/hardlink (kernel32). Cac ham o day mo voi FILE_FLAG_OPEN_REPARSE_POINT: tac dong len chinh lien ket, khong len dich.

    private const uint FILE_READ_ATTRIBUTES = 0x80, FILE_WRITE_ATTRIBUTES = 0x100;
    private const uint BACKUP_OPEN_LINK = 0x02000000 | 0x00200000;   // FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FileBasicInfo { public long Creation, LastAccess, LastWrite, Change; public uint Attributes; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ByHandleInfo
    {
        public uint FileAttributes; public uint CtLo, CtHi, AtLo, AtHi, WtLo, WtHi;
        public uint Volume, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, int cls, ref FileBasicInfo info, uint size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out ByHandleInfo info);

    /// <summary>So hardlink cua file (1 = chi co mot ten); null neu khong doc duoc.</summary>
    public static int? HardLinkCount(string path)
    {
        try
        {
            using var h = CreateFileW(path, FILE_READ_ATTRIBUTES, 7, IntPtr.Zero, 3, BACKUP_OPEN_LINK, IntPtr.Zero);
            if (h.IsInvalid || !GetFileInformationByHandle(h, out var i)) return null;
            return (int)i.NumberOfLinks;
        }
        catch { return null; }
    }

    /// <summary>Bo ReadOnly cua CHINH muc nay (lien ket thi khong theo dich). false neu khong the (de xoa that bai thay vi doi file goc).</summary>
    private static bool ClearReadOnlyViaHandle(string path)
    {
        try
        {
            using var h = CreateFileW(path, FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES, 7, IntPtr.Zero, 3, BACKUP_OPEN_LINK, IntPtr.Zero);
            if (h.IsInvalid || !GetFileInformationByHandle(h, out var cur)) return false;
            if ((cur.FileAttributes & 1) == 0) return true;
            var bi = new FileBasicInfo { Attributes = cur.FileAttributes & ~1u & 0x27 };   // chi giu cac bit file thuong (Hidden/System/Archive); ReadOnly bo
            if (bi.Attributes == 0) bi.Attributes = 0x80;   // NORMAL
            return SetFileInformationByHandle(h, 0, ref bi, (uint)System.Runtime.InteropServices.Marshal.SizeOf<FileBasicInfo>());
        }
        catch { return false; }
    }

    /// <summary>
    /// Chuan bi xoa mot file: bo ReadOnly neu co. File co nhieu hardlink (zalo-cap chia se voi ban cai goc) hoac lien ket KHONG bi doi thuoc tinh
    /// qua duong dan (se doi file goc); tra ve false khi ReadOnly ma khong an toan bo.
    /// </summary>
    private static bool ClearReadOnlyFile(string path, bool isLink = false)
    {
        FileAttributes a;
        try { a = File.GetAttributes(path); } catch { return true; }
        if ((a & FileAttributes.ReadOnly) == 0) return true;
        if (isLink) return ClearReadOnlyViaHandle(path);
        var n = HardLinkCount(path);
        if (n != 1) return false;   // nhieu ten hoac khong ro: khong dong vao file goc
        try { File.SetAttributes(path, a & ~FileAttributes.ReadOnly); return true; } catch { return false; }
    }

    private static void DeleteTree(DirectoryInfo dir, ref int failed)
    {
        List<FileSystemInfo> items;
        try { items = dir.EnumerateFileSystemInfos("*", All).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; return; }
        foreach (var i in items)
        {
            try
            {
                if (IsLink(i))
                {
                    // chi go lien ket, khong cham dich
                    if ((i.Attributes & FileAttributes.ReadOnly) != 0 && !ClearReadOnlyViaHandle(i.FullName)) { failed++; continue; }
                    if (i is DirectoryInfo) Directory.Delete(i.FullName, false);
                    else File.Delete(i.FullName);
                }
                else if (i is DirectoryInfo sub) DeleteTree(sub, ref failed);
                else if (!ClearReadOnlyFile(i.FullName)) failed++;
                else i.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; }
        }
        try
        {
            if (!dir.EnumerateFileSystemInfos("*", All).Any())
            {
                if ((dir.Attributes & FileAttributes.ReadOnly) != 0) dir.Attributes &= ~FileAttributes.ReadOnly;
                dir.Delete(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; }
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
