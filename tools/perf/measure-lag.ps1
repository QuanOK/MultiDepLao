# CHI DOC. Do do tre phan hoi cua so: gui SendMessageTimeout(hwnd, WM_NULL, SMTO_ABORTIFHUNG, 2000) dinh ky toi
#   - cua so chinh cua app THU (PID cua app), va
#   - cua so lon nhat cua tung Zalo THU (PID lay tu <DataDir>\profiles\<id>\mz.pid).
# Khong gui gi khac, khong doc noi dung cua so, khong ghi tieu de. Chi nham vao cua so cua ban thu.
# Giai doan: doc tu -PhaseFile (mot dong, ten giai doan) moi ~100 ms, ghi vao cot phase.
# CSV: t_ms,phase,target,lat_ms,ok   (ok=0: timeout/hung -> lat_ms = thoi gian da cho)
# Chay: powershell -File measure-lag.ps1 -AppPid <pid> -DataDir <portable data> -Out lag.csv -PhaseFile phase.txt -Seconds 600
# Dung som: tao file <Out>.stop hoac het -Seconds.
param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory)][string]$DataDir,
    [Parameter(Mandatory)][string]$Out,
    [string]$PhaseFile = '',
    [int]$Seconds = 600,
    [int]$IntervalMs = 50,
    [int]$TimeoutMs = 2000
)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;

public static class LagProbe
{
    delegate bool EnumCb(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32")] static extern bool EnumWindows(EnumCb cb, IntPtr l);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);

    static volatile string phase = "";
    static volatile bool stop;
    static readonly object wlock = new object();
    static StreamWriter writer;
    static Stopwatch clock = Stopwatch.StartNew();

    static IntPtr LargestWindowOf(uint pid)
    {
        IntPtr best = IntPtr.Zero; long bestArea = 0;
        EnumWindows((h, l) =>
        {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid) return true;
            RECT r; if (!GetWindowRect(h, out r)) return true;
            long a = (long)(r.R - r.L) * (r.B - r.T);
            if (a > bestArea) { bestArea = a; best = h; }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    static uint ReadPid(string file)
    {
        try
        {
            string s;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs)) s = sr.ReadToEnd();
            var m = Regex.Match(s, "\"pid\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(s, "^\\s*(\\d+)");
            return m.Success ? uint.Parse(m.Groups[1].Value) : 0;
        }
        catch { return 0; }
    }

    static void Probe(string name, Func<uint> pidOf, int interval, int timeout)
    {
        IntPtr hwnd = IntPtr.Zero; uint curPid = 0; long lastResolve = -10000;
        while (!stop)
        {
            long now = clock.ElapsedMilliseconds;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || now - lastResolve > 1500)
            {
                uint pid = pidOf();
                if (pid != curPid) { curPid = pid; hwnd = IntPtr.Zero; }
                lastResolve = now;
                if (pid != 0) hwnd = LargestWindowOf(pid); else hwnd = IntPtr.Zero;
            }
            if (hwnd != IntPtr.Zero)
            {
                IntPtr res; long t0 = Stopwatch.GetTimestamp();
                IntPtr ok = SendMessageTimeout(hwnd, 0 /*WM_NULL*/, IntPtr.Zero, IntPtr.Zero, 0x2 /*SMTO_ABORTIFHUNG*/, (uint)timeout, out res);
                double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                lock (wlock) writer.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0},{1},{2},{3:F2},{4}", now, phase, name, ms, ok != IntPtr.Zero ? 1 : 0));
            }
            Thread.Sleep(interval);
        }
    }

    public static void Run(uint appPid, string dataDir, string outFile, string phaseFile, int seconds, int interval, int timeout)
    {
        timeBeginPeriod(1);
        writer = new StreamWriter(new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite));
        writer.WriteLine("t_ms,phase,target,lat_ms,ok");
        var threads = new List<Thread>();
        Action<string, Func<uint>> add = (n, f) => { var t = new Thread(() => Probe(n, f, interval, timeout)) { IsBackground = true }; t.Start(); threads.Add(t); };
        add("app", () => appPid);
        foreach (var d in Directory.GetDirectories(Path.Combine(dataDir, "profiles")))
        {
            string id = Path.GetFileName(d), pf = Path.Combine(d, "mz.pid");
            add(id, () => ReadPid(pf));
        }
        string stopFile = outFile + ".stop";
        long end = clock.ElapsedMilliseconds + seconds * 1000L, lastFlush = 0;
        while (clock.ElapsedMilliseconds < end && !File.Exists(stopFile))
        {
            if (phaseFile != "") { try { using (var fs = new FileStream(phaseFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var sr = new StreamReader(fs)) phase = sr.ReadToEnd().Trim().Replace(",", "_"); } catch { } }
            if (clock.ElapsedMilliseconds - lastFlush > 1000) { lock (wlock) writer.Flush(); lastFlush = clock.ElapsedMilliseconds; }
            Thread.Sleep(100);
        }
        stop = true;
        foreach (var t in threads) t.Join(3000);
        lock (wlock) { writer.Flush(); writer.Dispose(); }
    }
}
"@
[LagProbe]::Run([uint32]$AppPid, $DataDir, $Out, $PhaseFile, $Seconds, $IntervalMs, $TimeoutMs)

