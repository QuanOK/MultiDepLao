using System.Diagnostics;
using MultiDepLao.Core;

namespace MultiDepLao.Tests;

public sealed class StorageFixture : IDisposable
{
    public string Tmp { get; } = Path.Combine(Path.GetTempPath(), "mz-stor-" + Guid.NewGuid().ToString("N")[..8]);
    public string RootDir => Path.Combine(Tmp, "data");
    public string Outside => Path.Combine(Tmp, "outside");
    public AppPaths Paths { get; }

    public StorageFixture()
    {
        Directory.CreateDirectory(RootDir); Directory.CreateDirectory(Outside);
        Paths = new AppPaths(RootDir);
    }

    public string File_(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    public string Canary => Path.Combine(Outside, "canary.txt");
    public void MakeCanary() => File_(Canary, 123);

    public static void Junction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!; p.WaitForExit();
        Assert.True(Directory.Exists(link), "mklink /J that bai");
    }

    public StorageContext Ctx(string[]? ids = null, string? owner = null, Func<string, bool>? running = null, bool any = false, Func<int, bool>? alive = null) => new()
    {
        Paths = Paths, ConfigIds = ids ?? Array.Empty<string>(), CaptureOwnerId = owner,
        IsRunning = running ?? (_ => false), AnyRunning = () => any, IsPidAlive = alive ?? (_ => false),
    };

    public void Dispose()
    {
        try
        {
            // go junction truoc de khong bao gio xoa nham dich
            foreach (var d in Directory.EnumerateDirectories(Tmp, "*", SearchOption.AllDirectories).ToList())
                try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) Directory.Delete(d, false); } catch { }
            Directory.Delete(Tmp, true);
        }
        catch { }
    }
}

public class StorageCleanupTests : IDisposable
{
    private readonly StorageFixture _f = new();   // goc rieng cho tung test
    public void Dispose() => _f.Dispose();

    private string Prof(string id) => Path.Combine(_f.Paths.ProfilesRoot, id);

    // ---------- allowlist

    [Fact]
    public void Orphan_profile_allowed_when_not_in_config()
    {
        _f.File_(Path.Combine(Prof("acc-71"), "a.bin"), 10);
        Assert.True(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanProfile, Prof("acc-71"), out _));
    }

    [Fact]
    public void Profile_in_config_refused()
    {
        _f.File_(Path.Combine(Prof("acc-72"), "a.bin"), 10);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(new[] { "acc-72" }), CleanupKind.OrphanProfile, Prof("acc-72"), out var r));
        Assert.Equal("inconfig", r);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(new[] { "ACC-72" }), CleanupKind.OrphanProfile, Prof("acc-72"), out _));   // khong phan biet hoa thuong
    }

    [Theory]
    [InlineData("spike-e")]
    [InlineData("acc-1")]
    [InlineData("acc-abc")]
    [InlineData("x")]
    [InlineData("acc-0001")]
    public void Profile_with_foreign_id_format_refused(string id)
    {
        _f.File_(Path.Combine(Prof(id), "a.bin"), 10);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanProfile, Prof(id), out var r));
        Assert.Equal("badid", r);
    }

    [Fact]
    public void Running_profile_refused_by_manager_or_live_pidfile()
    {
        _f.File_(Path.Combine(Prof("acc-73"), "a.bin"), 10);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(running: id => id == "acc-73"), CleanupKind.OrphanProfile, Prof("acc-73"), out var r1));
        Assert.Equal("running", r1);

        PidRecord.Write(Path.Combine(Prof("acc-73"), "mz.pid"), 4242, DateTime.UtcNow);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(alive: pid => pid == 4242), CleanupKind.OrphanProfile, Prof("acc-73"), out var r2));
        Assert.Equal("running", r2);
        Assert.True(StorageCleanupPolicy.IsAllowed(_f.Ctx(alive: _ => false), CleanupKind.OrphanProfile, Prof("acc-73"), out _));   // PID chet
    }

    [Fact]
    public void Corrupt_pidfile_keeps_profile()
    {
        _f.File_(Path.Combine(Prof("acc-74"), "mz.pid"), 0);
        File.WriteAllText(Path.Combine(Prof("acc-74"), "mz.pid"), "rac");
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanProfile, Prof("acc-74"), out _));
    }

    [Fact]
    public void Paths_outside_root_dotdot_and_root_refused()
    {
        _f.File_(Path.Combine(_f.Outside, "acc-75", "a.bin"), 10);
        var ctx = _f.Ctx();
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanProfile, Path.Combine(_f.Outside, "acc-75"), out var r1));
        Assert.Equal("outside", r1);
        // ".." thoat khoi goc
        _f.File_(Path.Combine(Prof("acc-76"), "a.bin"), 1);
        var dd = Path.Combine(_f.Paths.ProfilesRoot, "acc-76", "..", "..", "..", "outside", "acc-75");
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanProfile, dd, out _));
        // ".." van nam trong goc cung bi tu choi
        var dd2 = Path.Combine(_f.Paths.ProfilesRoot, "x", "..", "acc-76");
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanProfile, dd2, out var r3));
        Assert.Equal("dotdot", r3);
        // goc du lieu, thu muc loai, rong
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanProfile, _f.RootDir, out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanProfile, _f.Paths.ProfilesRoot, out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.CapCopy, _f.Paths.CapRoot, out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanProfile, "", out _));
    }

    [Fact]
    public void Wrong_kind_for_location_refused()
    {
        _f.File_(Path.Combine(Prof("acc-77"), "a.bin"), 10);
        // profiles\acc-77 khong the bi don nhu CapCopy/OrphanWeb
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.CapCopy, Prof("acc-77"), out var r));
        Assert.Equal("notdirect", r);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanWeb, Prof("acc-77"), out _));
        // sau hon mot cap
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanProfile, Path.Combine(Prof("acc-77"), "sub"), out _));
    }

    [Fact]
    public void Junction_at_candidate_refused_and_inside_not_followed()
    {
        _f.MakeCanary();
        var link = Prof("acc-78");
        StorageFixture.Junction(link, _f.Outside);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanProfile, link, out var r));
        Assert.Equal("reparse", r);
        Assert.Empty(StorageCleanupPolicy.Find(_f.Ctx()).Where(c => c.Name == "acc-78"));
        Assert.Equal(0, StorageScanner.SizeOf(link));   // khong di vao dich
        Assert.True(File.Exists(_f.Canary));
    }

    [Fact]
    public void Web_orphan_rules()
    {
        var eb = Path.Combine(_f.Paths.WebDataDir, "EBWebView");
        _f.File_(Path.Combine(eb, "acc-80", "Cookies"), 20);
        _f.File_(Path.Combine(eb, "Default", "x"), 20);
        _f.File_(Path.Combine(eb, "acc-81", "Cookies"), 20);
        var ctx = _f.Ctx(new[] { "acc-81" });
        Assert.True(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanWeb, Path.Combine(eb, "acc-80"), out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanWeb, Path.Combine(eb, "acc-81"), out _));   // con trong config
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanWeb, Path.Combine(eb, "Default"), out _));  // khong phai id app tao
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanWeb, eb, out _));
    }

    [Fact]
    public void Cap_copy_rules()
    {
        _f.File_(Path.Combine(_f.Paths.CapRoot, "acc-90", "Zalo-1.0.0", "Zalo.exe"), 5);
        _f.File_(Path.Combine(_f.Paths.CapRoot, "acc-91", "Zalo-1.0.0", "Zalo.exe"), 5);
        _f.File_(Path.Combine(_f.Paths.CapRoot, "acc-92", "Zalo-1.0.0", "Zalo.exe"), 5);
        var ctx = _f.Ctx(new[] { "acc-90", "acc-91", "acc-92" }, owner: "acc-91", running: id => id == "acc-92");
        Assert.True(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.CapCopy, Path.Combine(_f.Paths.CapRoot, "acc-90"), out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.CapCopy, Path.Combine(_f.Paths.CapRoot, "acc-91"), out var r1));   // chu quyen chup
        Assert.Equal("owner", r1);
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.CapCopy, Path.Combine(_f.Paths.CapRoot, "acc-92"), out var r2));   // dang chay
        Assert.Equal("running", r2);
    }

    [Fact]
    public void Nocap_keeps_newest_and_all_when_anything_running()
    {
        foreach (var v in new[] { "Zalo-1.2.0", "Zalo-1.10.0", "Zalo-1.9.0", "junk" })
        {
            _f.File_(Path.Combine(_f.Paths.NoCapRoot, v, "Zalo.exe"), 3);
            _f.File_(Path.Combine(_f.Paths.NoCapRoot, v, ZaloInstall.CompleteMarker), 1);
        }
        var ctx = _f.Ctx();
        Assert.True(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldNoCap, Path.Combine(_f.Paths.NoCapRoot, "Zalo-1.2.0"), out _));
        Assert.True(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldNoCap, Path.Combine(_f.Paths.NoCapRoot, "Zalo-1.9.0"), out _));   // 1.9 < 1.10 (so sanh theo so)
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldNoCap, Path.Combine(_f.Paths.NoCapRoot, "Zalo-1.10.0"), out var r));
        Assert.Equal("newest", r);
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldNoCap, Path.Combine(_f.Paths.NoCapRoot, "junk"), out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(any: true), CleanupKind.OldNoCap, Path.Combine(_f.Paths.NoCapRoot, "Zalo-1.2.0"), out var r2));
        Assert.Equal("running", r2);
    }

    [Fact]
    public void Logs_active_and_foreign_files_refused()
    {
        var logs = _f.Paths.LogsDir;
        foreach (var n in new[] { "app.log", "app.1.log", "app.4.log", "crash-20261101-120000.txt", "notes.txt", "app.0.log", "app.1.log.bak" })
            _f.File_(Path.Combine(logs, n), 7);
        _f.File_(Path.Combine(logs, "favicons", "x.png"), 7);
        var ctx = _f.Ctx();
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldLog, Path.Combine(logs, "app.log"), out _));   // dang ghi
        Assert.True(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldLog, Path.Combine(logs, "app.1.log"), out _));
        Assert.True(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldLog, Path.Combine(logs, "app.4.log"), out _));
        Assert.True(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldLog, Path.Combine(logs, "crash-20261101-120000.txt"), out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldLog, Path.Combine(logs, "notes.txt"), out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldLog, Path.Combine(logs, "app.0.log"), out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldLog, Path.Combine(logs, "app.1.log.bak"), out _));
        Assert.False(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OldLog, Path.Combine(logs, "favicons"), out _));
        var found = StorageCleanupPolicy.Find(ctx).Where(c => c.Kind == CleanupKind.OldLog).Select(c => c.Name).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "app.1.log", "app.4.log", "crash-20261101-120000.txt" }, found);
    }

    // ---------- tinh dung luong

    [Fact]
    public void SizeOf_sums_files_and_skips_junction()
    {
        var d = Path.Combine(_f.RootDir, "avatars");
        _f.File_(Path.Combine(d, "a.png"), 100);
        _f.File_(Path.Combine(d, "sub", "b.png"), 250);
        _f.MakeCanary();
        StorageFixture.Junction(Path.Combine(d, "link"), _f.Outside);
        Assert.Equal(350, StorageScanner.SizeOf(d));
        Assert.Equal(0, StorageScanner.SizeOf(Path.Combine(d, "khong-co")));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5L * 1024 * 1024, "5.0 MB")]
    [InlineData(3L * 1024 * 1024 * 1024 / 2, "1.5 GB")]
    public void FormatBytes(long b, string s) => Assert.Equal(s, StorageScanner.FormatBytes(b));

    [Fact]
    public void Scan_totals_match_hand_count()
    {
        var f = new StorageFixture();   // goc rieng: khong lan voi test khac
        try
        {
            f.File_(Path.Combine(f.Paths.ProfilesRoot, "acc-01", "d.bin"), 1000);
            f.File_(Path.Combine(f.Paths.ProfilesRoot, "acc-01", "n", "e.bin"), 500);
            f.File_(Path.Combine(f.Paths.ProfilesRoot, "acc-09", "o.bin"), 300);          // mo coi
            f.File_(Path.Combine(f.Paths.WebDataDir, "EBWebView", "acc-02", "c"), 200);     // web theo tk
            f.File_(Path.Combine(f.Paths.WebDataDir, "EBWebView", "acc-08", "c"), 40);      // web mo coi
            f.File_(Path.Combine(f.Paths.WebDataDir, "EBWebView", "Default", "c"), 60);     // dung chung
            f.File_(Path.Combine(f.Paths.NoCapRoot, "Zalo-1.0.0", "Zalo.exe"), 4000);
            f.File_(Path.Combine(f.Paths.LogsDir, "app.log"), 70);
            f.File_(Path.Combine(f.Paths.LogsDir, "app.1.log"), 30);
            f.File_(Path.Combine(f.Paths.AvatarsDir, "acc-01.png"), 11);
            f.File_(Path.Combine(f.Paths.TmpDir, "t"), 9);
            f.File_(f.Paths.ConfigFile, 5);
            f.MakeCanary();
            StorageFixture.Junction(Path.Combine(f.Paths.ProfilesRoot, "acc-01", "lnk"), f.Outside);   // khong duoc tinh

            var rep = StorageScanner.Scan(f.Ctx(new[] { "acc-01", "acc-02" }), new[]
            {
                new StorageAccount("acc-01", "Mot", false), new StorageAccount("acc-02", "Hai", true),
            });
            long Row(StorageGroup g) => rep.Rows.Where(r => r.Group == g).Sum(r => r.Bytes);
            Assert.Equal(1500, rep.Rows.Single(r => r.Id == "acc-01").Bytes);
            Assert.Equal(200, rep.Rows.Single(r => r.Id == "acc-02").Bytes);
            Assert.Equal(60, Row(StorageGroup.WebShared));
            Assert.Equal(4000, Row(StorageGroup.NoCap));
            Assert.Equal(100, Row(StorageGroup.Logs));
            Assert.Equal(11, Row(StorageGroup.Avatars));
            Assert.Equal(340, Row(StorageGroup.Leftover));   // 300 + 40
            Assert.Equal(14, Row(StorageGroup.Other));       // tmp 9 + config 5
            Assert.Equal(1500 + 200 + 60 + 4000 + 100 + 11 + 340 + 14, rep.TotalBytes);
            Assert.Contains(rep.Cleanup, c => c.Item.Name == "acc-09" && c.Bytes == 300);
            Assert.Contains(rep.Cleanup, c => c.Item.Name == "app.1.log" && c.Bytes == 30);
            Assert.True(rep.FreeBytes > 0);
            Assert.True(File.Exists(f.Canary));
        }
        finally { f.Dispose(); }
    }

    // ---------- xoa

    [Fact]
    public void Delete_orphan_removes_it_and_keeps_canary_behind_inner_junction()
    {
        _f.MakeCanary();
        var d = Prof("acc-60");
        _f.File_(Path.Combine(d, "a.bin"), 100);
        _f.File_(Path.Combine(d, "sub", "b.bin"), 50);
        var ro = _f.File_(Path.Combine(d, "sub", "ro.bin"), 5);
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        StorageFixture.Junction(Path.Combine(d, "sub", "link"), _f.Outside);
        var keep = _f.File_(Path.Combine(Prof("acc-61"), "keep.bin"), 10);   // trong config: phai con

        var ctx = _f.Ctx(new[] { "acc-61" });
        var r = StorageScanner.Delete(ctx, new CleanupCandidate(CleanupKind.OrphanProfile, d, "acc-60"));
        Assert.True(r.Ok);
        Assert.Equal(155, r.FreedBytes);
        Assert.False(Directory.Exists(d));
        Assert.True(File.Exists(_f.Canary));        // dich cua junction con nguyen
        Assert.True(File.Exists(keep));
    }

    [Fact]
    public void Delete_refuses_config_profile_outside_and_root()
    {
        _f.MakeCanary();
        var live = _f.File_(Path.Combine(Prof("acc-62"), "x.bin"), 10);
        var ctx = _f.Ctx(new[] { "acc-62" });
        Assert.False(StorageScanner.Delete(ctx, new CleanupCandidate(CleanupKind.OrphanProfile, Prof("acc-62"), "acc-62")).Ok);
        Assert.False(StorageScanner.Delete(ctx, new CleanupCandidate(CleanupKind.OrphanProfile, _f.Outside, "outside")).Ok);
        Assert.False(StorageScanner.Delete(ctx, new CleanupCandidate(CleanupKind.CapCopy, _f.RootDir, "root")).Ok);
        Assert.False(StorageScanner.Delete(ctx, new CleanupCandidate(CleanupKind.OldLog, _f.Paths.ConfigFile, "config")).Ok);
        Assert.True(File.Exists(live)); Assert.True(File.Exists(_f.Canary)); Assert.True(Directory.Exists(_f.RootDir));
    }

    [Fact]
    public void Delete_refuses_junction_candidate_and_leaves_target()
    {
        _f.MakeCanary();
        var cap = Path.Combine(_f.Paths.CapRoot, "acc-63");
        StorageFixture.Junction(cap, _f.Outside);
        var r = StorageScanner.Delete(_f.Ctx(), new CleanupCandidate(CleanupKind.CapCopy, cap, "acc-63"));
        Assert.False(r.Ok);
        Assert.True(File.Exists(_f.Canary));
        Assert.True(Directory.Exists(cap));   // khong dong vao ca lien ket
    }

    [Fact]
    public void Delete_refuses_when_running_state_changes_after_listing()
    {
        var d = Path.Combine(_f.Paths.CapRoot, "acc-64");
        _f.File_(Path.Combine(d, "Zalo-1.0.0", "Zalo.exe"), 5);
        var cand = new CleanupCandidate(CleanupKind.CapCopy, d, "acc-64");
        Assert.False(StorageScanner.Delete(_f.Ctx(running: id => id == "acc-64"), cand).Ok);   // xet lai luc xoa
        Assert.True(Directory.Exists(d));
        Assert.True(StorageScanner.Delete(_f.Ctx(), cand).Ok);
        Assert.False(Directory.Exists(d));
    }

    [Fact]
    public void Delete_log_file_only_rotated()
    {
        var a = _f.File_(Path.Combine(_f.Paths.LogsDir, "app.log"), 9);
        var b = _f.File_(Path.Combine(_f.Paths.LogsDir, "app.2.log"), 9);
        Assert.False(StorageScanner.Delete(_f.Ctx(), new CleanupCandidate(CleanupKind.OldLog, a, "app.log")).Ok);
        Assert.True(StorageScanner.Delete(_f.Ctx(), new CleanupCandidate(CleanupKind.OldLog, b, "app.2.log")).Ok);
        Assert.True(File.Exists(a)); Assert.False(File.Exists(b));
    }

    // ---------- hoi quy soat cheo A9

    [Fact]
    public void Intermediate_junction_refused_for_every_kind_and_not_scanned()
    {
        // thu muc loai la junction tro ra ngoai, ben trong co thu muc trung ten hop le
        _f.MakeCanary();
        var kinds = new (string dir, CleanupKind kind, string item)[]
        {
            (_f.Paths.ProfilesRoot, CleanupKind.OrphanProfile, "acc-50"),
            (Path.Combine(_f.Paths.WebDataDir, "EBWebView"), CleanupKind.OrphanWeb, "acc-50"),
            (_f.Paths.CapRoot, CleanupKind.CapCopy, "acc-50"),
            (_f.Paths.LogsDir, CleanupKind.OldLog, "app.1.log"),
        };
        int n = 0;
        foreach (var (dir, kind, item) in kinds)
        {
            var target = Path.Combine(_f.Tmp, "decoy" + n++);
            var itemPath = Path.Combine(target, item);
            if (kind == CleanupKind.OldLog) _f.File_(itemPath, 40); else _f.File_(Path.Combine(itemPath, "a.bin"), 40);
            StorageFixture.Junction(dir, target);
            var via = Path.Combine(dir, item);
            Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), kind, via, out var r), kind.ToString());
            Assert.Equal("reparse", r);
            Assert.False(StorageScanner.Delete(_f.Ctx(), new CleanupCandidate(kind, via, item)).Ok);
            Assert.True(kind == CleanupKind.OldLog ? File.Exists(itemPath) : Directory.Exists(itemPath));
            Assert.Empty(StorageCleanupPolicy.Find(_f.Ctx()));
            Directory.Delete(dir, false);   // go junction
        }
        // zalo-nocap la junction
        var nt = Path.Combine(_f.Tmp, "decoyN");
        _f.File_(Path.Combine(nt, "Zalo-1.0.0", "Zalo.exe"), 3); _f.File_(Path.Combine(nt, "Zalo-1.0.0", ZaloInstall.CompleteMarker), 1);
        _f.File_(Path.Combine(nt, "Zalo-2.0.0", "Zalo.exe"), 3); _f.File_(Path.Combine(nt, "Zalo-2.0.0", ZaloInstall.CompleteMarker), 1);
        StorageFixture.Junction(_f.Paths.NoCapRoot, nt);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OldNoCap, Path.Combine(_f.Paths.NoCapRoot, "Zalo-1.0.0"), out _));
        Assert.Equal(0, StorageScanner.Scan(_f.Ctx(), Array.Empty<StorageAccount>()).Rows.Where(r => r.Group == StorageGroup.NoCap).Sum(r => r.Bytes));
        Assert.True(File.Exists(Path.Combine(nt, "Zalo-1.0.0", "Zalo.exe")));
    }

    [Fact]
    public void Web_dir_junction_in_the_middle_refused()
    {
        // web la junction -> web\EBWebView\acc-50 nam sau mot lien ket trung gian
        var t = Path.Combine(_f.Tmp, "decoyW");
        _f.File_(Path.Combine(t, "EBWebView", "acc-50", "a.bin"), 10);
        StorageFixture.Junction(_f.Paths.WebDataDir, t);
        var p = Path.Combine(_f.Paths.WebDataDir, "EBWebView", "acc-50");
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanWeb, p, out _));
        Assert.False(StorageScanner.Delete(_f.Ctx(), new CleanupCandidate(CleanupKind.OrphanWeb, p, "acc-50")).Ok);
        Assert.True(File.Exists(Path.Combine(t, "EBWebView", "acc-50", "a.bin")));
    }

    [Fact]
    public void Root_below_a_junction_ancestor_still_works()
    {
        // portable dat trong thu muc lien ket: to tien phia tren Root khong tinh
        var real = Path.Combine(_f.Tmp, "realparent");
        Directory.CreateDirectory(real);
        var link = Path.Combine(_f.Tmp, "linkparent");
        StorageFixture.Junction(link, real);
        var paths = new AppPaths(Path.Combine(link, "data"));
        var d = Path.Combine(paths.ProfilesRoot, "acc-51");
        _f.File_(Path.Combine(d, "a.bin"), 10);
        var ctx = new StorageContext { Paths = paths, ConfigIds = Array.Empty<string>() };
        Assert.True(StorageCleanupPolicy.IsAllowed(ctx, CleanupKind.OrphanProfile, d, out _));
    }

    private void Nocap(string v, bool complete = true, bool copying = false, bool exe = true)
    {
        var d = Path.Combine(_f.Paths.NoCapRoot, v);
        Directory.CreateDirectory(d);
        if (exe) _f.File_(Path.Combine(d, "Zalo.exe"), 3);
        if (complete) _f.File_(Path.Combine(d, ZaloInstall.CompleteMarker), 1);
        if (copying) _f.File_(Path.Combine(d, ZaloInstall.CopyingMarker), 1);
    }

    [Fact]
    public void Nocap_never_deletes_last_valid_copy_when_newer_is_copying_broken_or_linked()
    {
        var old = Path.Combine(_f.Paths.NoCapRoot, "Zalo-1.0.0");
        Nocap("Zalo-1.0.0");
        // ban moi dang chep
        Nocap("Zalo-2.0.0", complete: false, copying: true);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OldNoCap, old, out var r1));
        Assert.Equal("copying", r1);
        Directory.Delete(Path.Combine(_f.Paths.NoCapRoot, "Zalo-2.0.0"), true);
        // ban moi hong (khong Zalo.exe / khong danh dau)
        Nocap("Zalo-2.0.0", complete: false, exe: false);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OldNoCap, old, out var r2));
        Assert.Equal("newest", r2);
        Directory.Delete(Path.Combine(_f.Paths.NoCapRoot, "Zalo-2.0.0"), true);
        // ban moi la junction
        _f.File_(Path.Combine(_f.Tmp, "dec", "Zalo.exe"), 3); _f.File_(Path.Combine(_f.Tmp, "dec", ZaloInstall.CompleteMarker), 1);
        StorageFixture.Junction(Path.Combine(_f.Paths.NoCapRoot, "Zalo-2.0.0"), Path.Combine(_f.Tmp, "dec"));
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OldNoCap, old, out var r3));
        Assert.Equal("newest", r3);
        Directory.Delete(Path.Combine(_f.Paths.NoCapRoot, "Zalo-2.0.0"), false);
        // watcher dang chep
        Nocap("Zalo-2.0.0");
        var busy = new StorageContext { Paths = _f.Paths, ConfigIds = Array.Empty<string>(), NoCapBusy = () => true };
        Assert.False(StorageCleanupPolicy.IsAllowed(busy, CleanupKind.OldNoCap, old, out _));
        Assert.True(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OldNoCap, old, out _));   // doi chung: ban moi hop le -> don ban cu
    }

    [Fact]
    public void Delete_renames_first_and_leaves_no_valid_looking_copy_when_files_locked()
    {
        Nocap("Zalo-1.0.0");
        Nocap("Zalo-2.0.0");
        var d = Path.Combine(_f.Paths.NoCapRoot, "Zalo-1.0.0");
        var cand = new CleanupCandidate(CleanupKind.OldNoCap, d, "Zalo-1.0.0");
        using (var lockFs = new FileStream(Path.Combine(d, "Zalo.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r = StorageScanner.Delete(_f.Ctx(), cand);
            Assert.False(r.Ok);
            // hoac khong doi ten duoc (nguyen ven), hoac da doi ten: ten hop le khong con
            bool intact = Directory.Exists(d) && File.Exists(Path.Combine(d, "Zalo.exe")) && File.Exists(Path.Combine(d, ZaloInstall.CompleteMarker));
            bool renamed = !Directory.Exists(d);
            Assert.True(intact || renamed);
            if (r.Reason == "inuse") Assert.True(intact);
        }
        // sau khi nha khoa, lan don toi don het (neu con sot thi la .mz-trash-*, khong phai ten Zalo-x)
        var left = Directory.EnumerateDirectories(_f.Paths.NoCapRoot).Select(Path.GetFileName).ToList();
        Assert.All(left.Where(n => n!.StartsWith(".mz-trash-")), n => Assert.Null(ZaloInstall.ParseVersion(n!)));
        Assert.False(left.Contains("Zalo-1.0.0") && !File.Exists(Path.Combine(d, ZaloInstall.CompleteMarker)));
    }

    [Fact]
    public void Trash_leftover_listed_deleted_and_not_a_valid_copy_or_profile()
    {
        var tn = StorageCleanupPolicy.NewTrashName();
        var t = Path.Combine(_f.Paths.NoCapRoot, tn);
        _f.File_(Path.Combine(t, "Zalo.exe"), 3); _f.File_(Path.Combine(t, ZaloInstall.CompleteMarker), 1);
        var tp = Path.Combine(_f.Paths.ProfilesRoot, StorageCleanupPolicy.NewTrashName());
        _f.File_(Path.Combine(tp, "a"), 4);
        Assert.False(AppPaths.IsValidId(tn));
        Assert.Null(ZaloInstall.ParseVersion(tn));
        var found = StorageCleanupPolicy.Find(_f.Ctx());
        Assert.Equal(2, found.Count(c => c.Kind == CleanupKind.Trash));
        // ten gia khong duoc nhan
        _f.File_(Path.Combine(_f.Paths.ProfilesRoot, ".mz-trash-xyz", "a"), 1);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.Trash, Path.Combine(_f.Paths.ProfilesRoot, ".mz-trash-xyz"), out _));
        // khoa file trong trash -> con sot; nha khoa -> xoa het
        var cand = found.First(c => c.Path.StartsWith(_f.Paths.NoCapRoot, StringComparison.OrdinalIgnoreCase));
        using (var fs = new FileStream(Path.Combine(t, "Zalo.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r = StorageScanner.Delete(_f.Ctx(), cand);
            Assert.False(r.Ok); Assert.Equal("partial", r.Reason);
        }
        Assert.True(StorageScanner.Delete(_f.Ctx(), cand).Ok);
        Assert.False(Directory.Exists(t));
    }

    [Fact]
    public void Delete_orphan_renames_so_original_name_disappears()
    {
        var d = Prof("acc-55");
        _f.File_(Path.Combine(d, "a.bin"), 10);
        Assert.True(StorageScanner.Delete(_f.Ctx(), new CleanupCandidate(CleanupKind.OrphanProfile, d, "acc-55")).Ok);
        Assert.False(Directory.Exists(d));
        Assert.Empty(Directory.EnumerateDirectories(_f.Paths.ProfilesRoot));
    }

    [Fact]
    public void Lockfile_keeps_profile_and_cap_copy()
    {
        var d = Prof("acc-56");
        _f.File_(Path.Combine(d, "AppData", "Roaming", "ZaloData", "lockfile"), 0);
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanProfile, d, out var r));
        Assert.Equal("running", r);
        var cap = Path.Combine(_f.Paths.CapRoot, "acc-56");
        _f.File_(Path.Combine(cap, "Zalo.exe"), 1);   // ban sao ton tai that: phai bi chan vi lockfile, khong phai vi "missing"
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.CapCopy, cap, out var r2));
        Assert.Equal("running", r2);
    }

    [Theory]
    [InlineData(@"\\?\{ROOT}\profiles\acc-57")]
    [InlineData(@"\\server\share\profiles\acc-57")]
    [InlineData(@"{ROOT}\profiles\acc-57\.")]
    [InlineData(@"{ROOT}\PROFIL~1\acc-57")]
    public void Odd_path_forms_refused(string tpl)
    {
        _f.File_(Path.Combine(Prof("acc-57"), "a"), 1);
        var p = tpl.Replace("{ROOT}", _f.RootDir);
        // ".": GetFullPath chuan hoa ve chinh ban than -> chap nhan; cac dang con lai bi tu choi
        bool ok = StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OrphanProfile, p, out _);
        Assert.Equal(tpl.EndsWith(@"acc-57\.") , ok);
    }

    [Fact]
    public void File_symlink_log_refused_and_target_kept()
    {
        var target = _f.File_(Path.Combine(_f.Outside, "t.txt"), 5);
        var link = Path.Combine(_f.Paths.LogsDir, "app.3.log");
        Directory.CreateDirectory(_f.Paths.LogsDir);
        try { File.CreateSymbolicLink(link, target); } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return; }   // can quyen: bo qua
        Assert.False(StorageCleanupPolicy.IsAllowed(_f.Ctx(), CleanupKind.OldLog, link, out var r));
        Assert.Equal("reparse", r);
        Assert.True(File.Exists(target));
    }

    [Fact]
    public void Hardlinked_readonly_file_is_not_modified_and_deletion_fails()
    {
        var orig = _f.File_(Path.Combine(_f.Outside, "orig.bin"), 8);
        var cap = Path.Combine(_f.Paths.CapRoot, "acc-58", "Zalo-1.0.0", "x.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(cap)!);
        Assert.True(CreateHardLink(cap, orig, IntPtr.Zero));
        File.SetAttributes(orig, FileAttributes.ReadOnly);
        try
        {
            var r = StorageScanner.Delete(_f.Ctx(), new CleanupCandidate(CleanupKind.CapCopy, Path.Combine(_f.Paths.CapRoot, "acc-58"), "acc-58"));
            Assert.False(r.Ok);
            Assert.True((File.GetAttributes(orig) & FileAttributes.ReadOnly) != 0);   // file goc khong bi doi thuoc tinh
            Assert.True(File.Exists(orig));
        }
        finally { File.SetAttributes(orig, FileAttributes.Normal); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existing, IntPtr sa);

    [Fact]
    public void Readonly_junction_inside_tree_is_unlinked_target_kept()
    {
        _f.MakeCanary();
        var d = Prof("acc-59");
        _f.File_(Path.Combine(d, "a"), 1);
        var link = Path.Combine(d, "lnk");
        StorageFixture.Junction(link, _f.Outside);
        File.SetAttributes(link, File.GetAttributes(link) | FileAttributes.ReadOnly);   // ReadOnly cua chinh junction
        var r = StorageScanner.Delete(_f.Ctx(), new CleanupCandidate(CleanupKind.OrphanProfile, d, "acc-59"));
        Assert.True(r.Ok, "failed=" + r.Failed);
        Assert.True(File.Exists(_f.Canary));
    }

    [Fact]
    public void Find_never_lists_config_profiles_or_zalodata_like_paths()
    {
        _f.File_(Path.Combine(Prof("acc-65"), "d"), 1);
        _f.File_(Path.Combine(Prof("acc-66"), "d"), 1);
        var found = StorageCleanupPolicy.Find(_f.Ctx(new[] { "acc-65" }));
        Assert.DoesNotContain(found, c => c.Name == "acc-65");
        Assert.Contains(found, c => c.Kind == CleanupKind.OrphanProfile && c.Name == "acc-66");
        Assert.All(found, c => Assert.True(AppPaths.IsUnder(c.Path, _f.RootDir)));
    }
}
