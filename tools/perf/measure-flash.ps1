# Bo do "nhay" cua so Zalo (Phase 5 3c). CHI DOC: khong gui message, khong doi gi tren cua so nao.
# Dot-source roi dung lop [FlashMeter]:
#   . tools\perf\measure-flash.ps1
#   [FlashMeter]::Root = '<thu muc zalo-nocap cua ban thu>'   # chi theo doi tien trinh co exe nam duoi thu muc nay
#   [FlashMeter]::App  = <hwnd cua so app thu>                 # de danh dau "nam trong cua so app"
#   [FlashMeter]::Start(); [FlashMeter]::Reset(); ...; $iv = [FlashMeter]::Snapshot()
# Cach do: hook WinEvent OUT-OF-CONTEXT (SHOW/HIDE/LOCATIONCHANGE/DESTROY, toan he thong, loc theo exe) + poll EnumWindows
# moi PollMs ms (timeBeginPeriod 1). Voi moi cua so top-level cua tien trinh Zalo thu:
#   raw = WS_VISIBLE && !iconic && rect giao mot man hinh (MonitorFromRect != 0)
#   eff = raw && !cloaked (DWM) && !(WS_EX_LAYERED va alpha = 0 qua GetLayeredWindowAttributes)  (= co pixel tren man hinh)
# Ghi khoang thoi gian [bat dau, ket thuc] moi lan raw/eff chuyen false->true->false. Khong doc tieu de/noi dung.
if (-not ('FlashMeter' -as [type])) {
Add-Type @"
using System; using System.Text; using System.Collections.Generic; using System.Diagnostics;
using System.Runtime.InteropServices; using System.Threading;
public class FlashMeter {
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rr, B; }
  [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public int x, y; }
  delegate bool EnumCb(IntPtr h, IntPtr l);
  delegate void WinEvCb(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint th, uint time);
  [DllImport("user32")] static extern bool EnumWindows(EnumCb c, IntPtr l);
  [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
  [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32")] static extern bool IsWindow(IntPtr h);
  [DllImport("user32")] static extern bool IsIconic(IntPtr h);
  [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32")] static extern IntPtr MonitorFromRect(ref R r, uint f);
  [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h, uint f);
  [DllImport("user32")] static extern IntPtr GetDesktopWindow();
  [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetLong(IntPtr h, int i);
  [DllImport("user32")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
  [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int cb);
  [DllImport("user32")] static extern IntPtr SetWinEventHook(uint a, uint b, IntPtr m, WinEvCb cb, uint pid, uint tid, uint f);
  [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr h);
  [DllImport("user32")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
  [DllImport("user32")] static extern bool TranslateMessage(ref MSG m);
  [DllImport("user32")] static extern IntPtr DispatchMessage(ref MSG m);
  [DllImport("user32")] static extern bool PostThreadMessage(uint tid, uint m, IntPtr w, IntPtr l);
  [DllImport("kernel32")] static extern uint GetCurrentThreadId();
  [DllImport("winmm")] static extern uint timeBeginPeriod(uint p);
  [DllImport("kernel32")] static extern IntPtr OpenProcess(uint a, bool i, uint p);
  [DllImport("kernel32")] static extern bool QueryFullProcessImageName(IntPtr h, uint f, StringBuilder b, ref int n);
  [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);

  public class Interval { public long Hwnd; public bool Eff; public double Start, End; public string Rect; public bool InsideApp; public string Src; public int Pid; }
  class St { public bool Raw, Eff; public double RawAt, EffAt; public string RawRect, EffRect; public bool RawIn, EffIn; public string RawSrc, EffSrc; public int Pid; }

  public static string Root = "";
  public static IntPtr App;
  public static int PollMs = 2;
  /// Ghi vet su kien (thoi gian, loai, hwnd, visible, rect, ex-style) cua cua so top-level Zalo thu; khong tieu de.
  public static bool Trace;
  static List<string> tr = new List<string>();
  static readonly Dictionary<IntPtr, string> lastSeen = new Dictionary<IntPtr, string>();
  public static string[] TakeTrace() { lock (L) { var a = tr.ToArray(); tr = new List<string>(); return a; } }
  public static long Polls, Events;
  static readonly object L = new object();
  static readonly Dictionary<uint, bool> zcache = new Dictionary<uint, bool>();
  static readonly Dictionary<IntPtr, St> st = new Dictionary<IntPtr, St>();
  static List<Interval> iv = new List<Interval>();
  static readonly Stopwatch sw = Stopwatch.StartNew();
  static double epoch; public static DateTime EpochWall = DateTime.Now;
  static volatile bool stop; static uint hookTid; static WinEvCb cbRef; static EnumCb enumRef;

  static double Now() { return sw.Elapsed.TotalMilliseconds - epoch; }
  static bool IsZalo(uint pid) {
    bool v; lock (zcache) { if (zcache.TryGetValue(pid, out v)) return v; }
    v = false; IntPtr h = OpenProcess(0x1000, false, pid);
    if (h != IntPtr.Zero) { var sb = new StringBuilder(520); int n = 520; if (QueryFullProcessImageName(h, 0, sb, ref n)) v = sb.ToString().StartsWith(Root, StringComparison.OrdinalIgnoreCase); CloseHandle(h); }
    lock (zcache) zcache[pid] = v; return v;
  }
  static bool TopLevel(IntPtr h) { return GetAncestor(h, 1) == GetDesktopWindow(); }

  static void Eval(IntPtr h, string src) {
    bool alive = IsWindow(h);
    uint pid = 0; if (alive) GetWindowThreadProcessId(h, out pid);
    bool raw = false, eff = false; string rs = ""; bool inApp = false;
    if (alive && pid != 0 && IsZalo(pid) && TopLevel(h) && IsWindowVisible(h) && !IsIconic(h)) {
      R r; GetWindowRect(h, out r);
      if (r.Rr > r.L && r.B > r.T) {
        var rr = r; raw = MonitorFromRect(ref rr, 0) != IntPtr.Zero;
        if (raw) {
          rs = r.L + "," + r.T + " " + (r.Rr - r.L) + "x" + (r.B - r.T);
          int cl = 0; DwmGetWindowAttribute(h, 14, out cl, 4);
          bool transparent = false;
          long ex = GetLong(h, -20).ToInt64();
          if ((ex & 0x80000) != 0) { uint k, f; byte a; if (GetLayeredWindowAttributes(h, out k, out a, out f) && (f & 2) != 0 && a == 0) transparent = true; }
          eff = cl == 0 && !transparent;
          R a2; if (App != IntPtr.Zero && !IsIconic(App) && GetWindowRect(App, out a2))
            inApp = r.L >= a2.L - 4 && r.T >= a2.T - 4 && r.Rr <= a2.Rr + 4 && r.B <= a2.B + 4;
        }
      }
    }
    if (Trace && alive && pid != 0 && IsZalo(pid) && TopLevel(h)) {
      R r0; GetWindowRect(h, out r0);
      uint k0, f0; byte a0 = 255; bool la = GetLayeredWindowAttributes(h, out k0, out a0, out f0);
      string k = string.Format("vis={0} [{1},{2} {3}x{4}] ex={5:X} a={6}", IsWindowVisible(h), r0.L, r0.T, r0.Rr - r0.L, r0.B - r0.T, GetLong(h, -20).ToInt64(), la && (f0 & 2) != 0 ? a0.ToString() : "-");
      lock (L) {
        string prev; lastSeen.TryGetValue(h, out prev);
        if (src != "poll" || prev != k) { tr.Add(string.Format("{0:0.0} {1} {2:X} {3}", Now(), src, h.ToInt64(), k)); lastSeen[h] = k; }
      }
    }
    lock (L) {
      St s; if (!st.TryGetValue(h, out s)) { if (!raw) return; s = new St(); st[h] = s; }
      double t = Now();
      if (raw && !s.Raw) { s.Raw = true; s.RawAt = t; s.RawRect = rs; s.RawIn = inApp; s.RawSrc = src; s.Pid = (int)pid; }
      else if (!raw && s.Raw) { s.Raw = false; iv.Add(new Interval { Hwnd = h.ToInt64(), Eff = false, Start = s.RawAt, End = t, Rect = s.RawRect, InsideApp = s.RawIn, Src = s.RawSrc, Pid = s.Pid }); }
      else if (raw && s.Raw && !inApp) s.RawIn = false;
      if (eff && !s.Eff) { s.Eff = true; s.EffAt = t; s.EffRect = rs; s.EffIn = inApp; s.EffSrc = src; }
      else if (!eff && s.Eff) { s.Eff = false; iv.Add(new Interval { Hwnd = h.ToInt64(), Eff = true, Start = s.EffAt, End = t, Rect = s.EffRect, InsideApp = s.EffIn, Src = s.EffSrc, Pid = s.Pid }); }
      else if (eff && s.Eff && !inApp) s.EffIn = false;
      if (!alive) st.Remove(h);
    }
  }

  static void OnEvent(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint th, uint time) {
    if (ev == 3) { OnForeground(h); return; }
    if (h == IntPtr.Zero || obj != 0 || child != 0) return;
    uint pid; GetWindowThreadProcessId(h, out pid);
    if (pid == 0) { lock (L) { if (!st.ContainsKey(h)) return; } }
    else if (!IsZalo(pid)) return;
    Interlocked.Increment(ref Events);
    Eval(h, ev == 0x8002 ? "show" : ev == 0x8003 ? "hide" : ev == 0x800B ? "loc" : "ev");
  }

  public static void Start() {
    stop = false; timeBeginPeriod(1);
    var ready = new ManualResetEventSlim();
    var ht = new Thread(() => {
      hookTid = GetCurrentThreadId(); cbRef = OnEvent;
      var h1 = SetWinEventHook(0x8001, 0x8003, IntPtr.Zero, cbRef, 0, 0, 0x0002); // DESTROY..HIDE, OUTOFCONTEXT|SKIPOWNPROCESS
      var h2 = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, cbRef, 0, 0, 0x0002); // LOCATIONCHANGE
      var h3 = SetWinEventHook(3, 3, IntPtr.Zero, cbRef, 0, 0, 0); // FOREGROUND (ca tien trinh nay: cua so gia)
      ready.Set(); MSG m;
      while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessage(ref m); }
      UnhookWinEvent(h1); UnhookWinEvent(h2); UnhookWinEvent(h3);
    });
    ht.IsBackground = true; ht.Start(); ready.Wait();
    enumRef = (h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p != 0 && IsZalo(p)) Eval(h, "poll"); return true; };
    var pt = new Thread(() => {
      while (!stop) {
        EnumWindows(enumRef, IntPtr.Zero);
        IntPtr[] keys; lock (L) { keys = new IntPtr[st.Count]; st.Keys.CopyTo(keys, 0); }
        foreach (var k in keys) if (!IsWindow(k)) Eval(k, "gone");
        if (Dummy != IntPtr.Zero && App != IntPtr.Zero) ZTrack();
        Interlocked.Increment(ref Polls); Thread.Sleep(PollMs);
      }
    });
    pt.IsBackground = true; pt.Priority = ThreadPriority.AboveNormal; pt.Start();
  }
  public static void Stop() { stop = true; if (hookTid != 0) PostThreadMessage(hookTid, 0x12, IntPtr.Zero, IntPtr.Zero); }
  /// Bat dau ky do moi: xoa ket qua, moc thoi gian 0 = bay gio. Cua so dang hien duoc tinh tu 0.
  public static void Reset() {
    lock (L) { iv = new List<Interval>(); epoch = sw.Elapsed.TotalMilliseconds; EpochWall = DateTime.Now; foreach (var s in st.Values) { s.RawAt = 0; s.EffAt = 0; } Polls = 0; Events = 0; }
  }
  /// Ket qua ky do (khoang dang mo duoc dong tai thoi diem goi).
  public static Interval[] Snapshot() {
    lock (L) {
      var res = new List<Interval>(iv); double t = Now();
      foreach (var kv in st) {
        if (kv.Value.Raw) res.Add(new Interval { Hwnd = kv.Key.ToInt64(), Eff = false, Start = kv.Value.RawAt, End = t, Rect = kv.Value.RawRect + " (mo)", InsideApp = kv.Value.RawIn, Src = kv.Value.RawSrc, Pid = kv.Value.Pid });
        if (kv.Value.Eff) res.Add(new Interval { Hwnd = kv.Key.ToInt64(), Eff = true, Start = kv.Value.EffAt, End = t, Rect = kv.Value.EffRect + " (mo)", InsideApp = kv.Value.EffIn, Src = kv.Value.EffSrc, Pid = kv.Value.Pid });
      }
      return res.ToArray();
    }
  }
  // ---- foreground + thu tu Z (cua so gia cua bo do dat len tren app: app/Zalo co bi dua len truoc khong)
  public static IntPtr Dummy;
  public static List<string> Fg = new List<string>();
  static bool zAbove; static double zAt;
  public class ZIv { public double Start, End; }
  public static List<ZIv> ZList = new List<ZIv>();
  [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h, uint c);
  static string Who(IntPtr h) {
    if (h == IntPtr.Zero) return "none";
    if (h == App) return "app"; if (h == Dummy) return "dummy";
    uint p; GetWindowThreadProcessId(h, out p);
    if (p != 0 && IsZalo(p)) return "zalo";
    uint ap; GetWindowThreadProcessId(App, out ap); if (p == ap) return "app-other";
    return "other";
  }
  static void OnForeground(IntPtr h) { string w = Who(h); lock (L) Fg.Add(string.Format("{0:0} {1}", Now(), w)); }
  static bool AppAboveDummy() { var h = GetWindow(Dummy, 3); for (int i = 0; h != IntPtr.Zero && i < 5000; i++, h = GetWindow(h, 3)) if (h == App) return true; return false; }
  static void ZTrack() {
    bool a = AppAboveDummy(); double t = Now();
    lock (L) { if (a && !zAbove) { zAbove = true; zAt = t; } else if (!a && zAbove) { zAbove = false; ZList.Add(new ZIv { Start = zAt, End = t }); } }
  }
  public static string FgAndZ() {
    lock (L) {
      var z = new List<ZIv>(ZList); if (zAbove) z.Add(new ZIv { Start = zAt, End = Now() });
      var sb = new StringBuilder("fg=[" + string.Join(", ", Fg) + "] appTrenDummy=[");
      foreach (var x in z) sb.Append(string.Format("{0:0}-{1:0} ", x.Start, x.End));
      return sb.Append("]").ToString();
    }
  }
  public static void ResetFgZ() { lock (L) { Fg = new List<string>(); ZList = new List<ZIv>(); zAbove = false; } }
}
"@
}

# Tong ms bi lo, bo qua phan "hop le": khi tai khoan dang chon va da on dinh (sau $AllowAfterMs), cua so nam trong app.
function Get-FlashSummary($intervals, [bool]$Eff, [double]$AllowAfterMs = [double]::PositiveInfinity) {
    $tot = 0.0; $n = 0; $max = 0.0; $first = ''
    foreach ($i in $intervals) {
        if ($i.Eff -ne $Eff) { continue }
        # chi cua so co the la cua so chinh (>= 300x300): popup thong bao tin moi (352x82) la hanh vi dung cua Zalo
        if ($i.Rect -match ' (\d+)x(\d+)' -and ([int]$Matches[1] -lt 300 -or [int]$Matches[2] -lt 300)) { continue }
        $end = $i.End
        if ($i.InsideApp -and $end -gt $AllowAfterMs) { $end = [Math]::Max($i.Start, $AllowAfterMs) }
        $d = $end - $i.Start
        if ($d -le 0) { continue }
        $tot += $d; $n++; if ($d -gt $max) { $max = $d }
        if (-not $first) { $first = ('t={0:0}ms {1}ms [{2}] in={3} src={4}' -f $i.Start, [Math]::Round($d), $i.Rect, $i.InsideApp, $i.Src) }
    }
    [pscustomobject]@{ Ms = [Math]::Round($tot); N = $n; Max = [Math]::Round($max); First = $first }
}



