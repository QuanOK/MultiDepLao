using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MultiDepLao.Core;

/// <summary>Thong tin mot tien trinh. CommandLine co the null (khong dung WMI).</summary>
public sealed record ProcessInfo(int Pid, string Name, string? ExePath, DateTime CreatedUtc, string? CommandLine = null, int ParentPid = 0);

public interface IProcessProbe
{
    /// <summary>null neu tien trinh khong ton tai / da thoat.</summary>
    ProcessInfo? Get(int pid);
    /// <summary>Ket thuc tien trinh va ca cay con (taskkill /T /F).</summary>
    void KillTree(int pid);
    /// <summary>Liet ke tien trinh ten exeName co duong dan thoa exeFilter, kem dong lenh va PID cha (chi doc dong lenh cua tien trinh thoa bo loc). Mac dinh: rong.</summary>
    IReadOnlyList<ProcessInfo> ListByName(string exeName, Func<string, bool> exeFilter) => Array.Empty<ProcessInfo>();
    /// <summary>
    /// true neu doi tuong tien trinh da signaled (don xong han) hoac khong mo duoc/khong ton tai.
    /// false = tien trinh da co exit code nhung chua don xong (con giu khoa profile). Mac dinh true (probe gia).
    /// </summary>
    bool IsObjectSignaled(int pid) => true;
    /// <summary>Nhu IsObjectSignaled(pid) nhung PID da bi tai dung (thoi diem tao khac createdUtc) thi coi la da het.</summary>
    bool IsObjectSignaled(int pid, DateTime createdUtc) => IsObjectSignaled(pid);
}

public sealed class WinProcessProbe : IProcessProbe
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, char[] buf, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr h, out uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr h, uint ms);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint STILL_ACTIVE = 259;

    public bool IsObjectSignaled(int pid) => IsObjectSignaled(pid, default);

    public bool IsObjectSignaled(int pid, DateTime createdUtc)
    {
        if (pid <= 0) return true;
        var h = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return true;   // khong ton tai (hoac khong mo duoc): coi la da het
        try
        {
            // PID tai dung cho tien trinh khac (khac thoi diem tao): khong phai tien trinh dang cho -> da het
            if (createdUtc != default && GetProcessTimes(h, out var creation, out _, out _, out _)
                && (DateTime.FromFileTimeUtc(creation) - createdUtc).Duration() > SafetyGate.CreatedTolerance) return true;
            return WaitForSingleObject(h, 0) == 0;
        }
        finally { CloseHandle(h); }
    }

    public ProcessInfo? Get(int pid)
    {
        if (pid <= 0) return null;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 5) return new ProcessInfo(pid, "", null, DateTime.MinValue);   // ton tai nhung khong doc duoc -> cong an toan se tu choi
            return null;                                                                  // 87 = khong ton tai
        }
        try
        {
            if (!GetExitCodeProcess(h, out var code) || code != STILL_ACTIVE) return null;
            if (!GetProcessTimes(h, out var creation, out _, out _, out _)) return null;
            var buf = new char[1024]; int size = buf.Length;
            string? path = QueryFullProcessImageNameW(h, 0, buf, ref size) ? new string(buf, 0, size) : null;
            return new ProcessInfo(pid, path == null ? "" : Path.GetFileName(path), path, DateTime.FromFileTimeUtc(creation));
        }
        finally { CloseHandle(h); }
    }

    // ---------- liet ke kem dong lenh (chi doc, khong inject) ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);
    private const uint TH32CS_SNAPPROCESS = 2;

    public IReadOnlyList<ProcessInfo> ListByName(string exeName, Func<string, bool> exeFilter)
    {
        var res = new List<ProcessInfo>();
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == (IntPtr)(-1)) return res;
        var found = new List<(int pid, int ppid)>();
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref e))
                do
                {
                    if (string.Equals(e.szExeFile, exeName, StringComparison.OrdinalIgnoreCase))
                        found.Add(((int)e.th32ProcessID, (int)e.th32ParentProcessID));
                } while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        foreach (var (pid, ppid) in found)
        {
            var info = Get(pid);
            if (info?.ExePath == null || !exeFilter(info.ExePath)) continue;
            res.Add(info with { CommandLine = ReadCommandLine(pid), ParentPid = ppid });
        }
        return res;
    }

    /// <summary>Doc dong lenh qua NtQueryInformationProcess(ProcessCommandLineInformation=60); chi can QUERY_LIMITED. null neu loi.</summary>
    private static string? ReadCommandLine(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        IntPtr buf = IntPtr.Zero;
        try
        {
            int st = NtQueryInformationProcess(h, 60, IntPtr.Zero, 0, out int need);
            if (unchecked((uint)st) != 0xC0000004 || need <= 0 || need > 1 << 20) return null;
            buf = Marshal.AllocHGlobal(need);
            if (NtQueryInformationProcess(h, 60, buf, need, out _) != 0) return null;
            int len = (ushort)Marshal.ReadInt16(buf, 0);
            var p = Marshal.ReadIntPtr(buf, 8);
            if (len <= 0 || p == IntPtr.Zero) return null;
            long off = p.ToInt64() - buf.ToInt64();
            if (off < 0 || off + len > need) return null;
            return Marshal.PtrToStringUni(p, len / 2);
        }
        catch { return null; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); CloseHandle(h); }
    }
    public void KillTree(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: true); }
        catch (ArgumentException) { /* da thoat */ }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }
}

