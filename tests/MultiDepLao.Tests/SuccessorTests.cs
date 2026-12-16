using MultiDepLao.Core;

namespace MultiDepLao.Tests;

public class SuccessorTests : IDisposable
{
    private readonly TempRoot _t = new();
    private readonly AppPaths _p;
    private readonly FakeProbe _probe = new();
    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
    private DateTime _now = T0.AddMinutes(10);

    public SuccessorTests() { _p = _t.Paths; }
    public void Dispose() => _t.Dispose();

    private string NoCapExe => Path.Combine(_p.NoCapRoot, "Zalo-1", "Zalo.exe");
    private string CapExe(string id) => Path.Combine(_p.CapDir(id), "Zalo-1", "Zalo.exe");
    private string Ud(string id) => Path.Combine(_p.ProfileDir(id), "AppData", "Roaming", "ZaloData");

    private SuccessorFinder Finder(Func<string, bool>? sig = null) => new(_p, _probe, sig ?? (_ => true));

    private void Root(int pid, string exe, DateTime created, string? cmd = null) =>
        _probe.Procs[pid] = new ProcessInfo(pid, "Zalo.exe", exe, created, cmd ?? $"\"{exe}\"", 999);
    private void Child(int pid, int parent, string exe, string cmd, DateTime created) =>
        _probe.Procs[pid] = new ProcessInfo(pid, "Zalo.exe", exe, created, cmd, parent);
    private void ProfileChild(int pid, int parent, string exe, string userDataDir, DateTime created) =>
        Child(pid, parent, exe, $"\"{exe}\" --type=renderer --user-data-dir=\"{userDataDir}\" --lang=vi", created);

    private void Family(int rootPid, string exe, string id, DateTime created)
    {
        Root(rootPid, exe, created);
        ProfileChild(rootPid + 1, rootPid, exe, Ud(id), created.AddSeconds(1));
    }

    // ---------------- SuccessorFinder ----------------

    [Fact] public void Finds_NoCapRoot_WithProfileChild() { Family(200, NoCapExe, "acc-1", T0); Assert.Equal(200, Finder().Find("acc-1")?.Pid); }
    [Fact] public void Finds_CapCopyOfSameId() { Family(200, CapExe("acc-1"), "acc-1", T0); Assert.Equal(200, Finder().Find("acc-1")?.Pid); }
    [Fact] public void Rejects_CapCopyOfOtherId() { Family(200, CapExe("acc-2"), "acc-1", T0); Assert.Null(Finder().Find("acc-1")); }
    [Fact] public void Rejects_ExeOutsideOurCopies() { Family(200, @"C:\Users\x\AppData\Local\Programs\Zalo\Zalo-1\Zalo.exe", "acc-1", T0); Assert.Null(Finder().Find("acc-1")); }
    [Fact] public void Rejects_TypedProcessAsRoot()
    {
        Child(200, 999, NoCapExe, $"\"{NoCapExe}\" --type=utility --user-data-dir=\"{Ud("acc-1")}\"", T0);
        ProfileChild(201, 200, NoCapExe, Ud("acc-1"), T0);
        Assert.Null(Finder().Find("acc-1"));
    }
    [Fact] public void Rejects_UnreadableCommandLine()
    {
        _probe.Procs[200] = new ProcessInfo(200, "Zalo.exe", NoCapExe, T0, null, 999);
        ProfileChild(201, 200, NoCapExe, Ud("acc-1"), T0);
        Assert.Null(Finder().Find("acc-1"));
    }
    [Fact] public void Rejects_RootWithoutChild() { Root(200, NoCapExe, T0); Assert.Null(Finder().Find("acc-1")); }
    [Fact] public void Rejects_ChildOfOtherProfile_Acc1VsAcc10() { Family(200, NoCapExe, "acc-10", T0); Assert.Null(Finder().Find("acc-1")); Assert.Equal(200, Finder().Find("acc-10")?.Pid); }
    [Fact] public void Rejects_ChildWithRealZaloData()
    {
        Root(200, NoCapExe, T0);
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZaloData");
        ProfileChild(201, 200, NoCapExe, real, T0);
        Assert.Null(Finder().Find("acc-1"));
    }
    [Fact] public void Rejects_ChildOfAnotherRoot()
    {
        Root(200, NoCapExe, T0); Root(300, NoCapExe, T0);
        ProfileChild(301, 300, NoCapExe, Ud("acc-1"), T0);
        Assert.Equal(300, Finder().Find("acc-1")?.Pid);
    }
    [Fact] public void Rejects_BadSignature() { Family(200, NoCapExe, "acc-1", T0); Assert.Null(Finder(_ => false).Find("acc-1")); }
    [Fact] public void SignatureCheckThrows_IsRejected() { Family(200, NoCapExe, "acc-1", T0); Assert.Null(Finder(_ => throw new IOException()).Find("acc-1")); }
    [Fact] public void MultipleCandidates_PicksNewest()
    {
        Family(200, NoCapExe, "acc-1", T0); Family(300, NoCapExe, "acc-1", T0.AddSeconds(30)); Family(400, NoCapExe, "acc-1", T0.AddSeconds(10));
        Assert.Equal(300, Finder().Find("acc-1")?.Pid);
    }
    [Fact] public void ExcludesOldPid_WhenNewRootCreatedBeforeOldDied()
    {
        Family(100, NoCapExe, "acc-1", T0); Family(200, NoCapExe, "acc-1", T0.AddMilliseconds(-600));
        Assert.Equal(200, Finder().Find("acc-1", excludePid: 100)?.Pid);
    }
    [Fact] public void UserDataDir_Parsing()
    {
        Assert.Equal(@"C:\a b\c", SuccessorFinder.UserDataDir("\"x.exe\" --user-data-dir=\"C:\\a b\\c\" --x"));
        Assert.Equal(@"C:\a\c", SuccessorFinder.UserDataDir("x.exe --user-data-dir=C:\\a\\c --x"));
        Assert.Null(SuccessorFinder.UserDataDir("x.exe --type=gpu"));
    }

    [Fact] public void WinProcessProbe_ListByName_ReturnsCurrentProcess_WithCommandLineAndParent()
    {
        var me = Environment.ProcessPath!;
        var list = new WinProcessProbe().ListByName(Path.GetFileName(me), p => string.Equals(p, me, StringComparison.OrdinalIgnoreCase));
        var cur = list.FirstOrDefault(p => p.Pid == Environment.ProcessId);
        Assert.NotNull(cur);
        Assert.False(string.IsNullOrEmpty(cur!.CommandLine));
        Assert.True(cur.ParentPid > 0);
    }
    // ---------------- InstanceManager ----------------

    private InstanceManager Mgr(List<InstanceStatus> events, Func<CancellationToken, Task<string>>? resolver = null, TimeSpan? window = null)
    {
        var m = new InstanceManager(_p, _probe, new SafetyGate(_p, _probe), null,
            new InstanceManagerOptions
            {
                ExeResolver = resolver ?? (_ => throw new InvalidOperationException("khong duoc khoi chay")),
                Clock = () => _now, SuccessorWindow = window ?? InstanceManagerOptions.DefaultSuccessorWindow,
                Successors = Finder(),
            });
        m.StateChanged += events.Add;
        return m;
    }

    private void RunOld(string id, int pid)
    {
        Directory.CreateDirectory(_p.ProfileDir(id));
        Root(pid, NoCapExe, T0);
        PidRecord.Write(_p.PidFile(id), pid, T0);
    }

    [Fact] public void Poll_FollowsRestart_NewPidWrittenAndEventRaised()
    {
        var ev = new List<InstanceStatus>(); using var m = Mgr(ev);
        RunOld("acc-1", 100);
        Assert.Equal(new[] { "acc-1" }, m.AdoptRunning(new[] { "acc-1" }));
        _probe.Procs.Remove(100);
        _now = _now.AddSeconds(1); m.Poll();   // chua co ke nhiem: giu Running
        Assert.Equal(InstanceState.Running, m.GetStatus("acc-1").State);
        Assert.Equal(100, m.GetStatus("acc-1").Pid);
        Family(200, NoCapExe, "acc-1", _now);
        _now = _now.AddSeconds(1); ev.Clear(); m.Poll();
        var st = m.GetStatus("acc-1");
        Assert.Equal(InstanceState.Running, st.State); Assert.Equal(200, st.Pid);
        Assert.Equal(200, PidRecord.TryRead(_p.PidFile("acc-1"))!.Pid);
        Assert.Contains(ev, s => s.Pid == 200 && s.State == InstanceState.Running);
        Assert.True(m.IsRunning("acc-1"));
    }

    [Fact] public void Poll_NewRootBornBeforeOldDied_IsFollowed()
    {
        var ev = new List<InstanceStatus>(); using var m = Mgr(ev);
        RunOld("acc-1", 100); m.AdoptRunning(new[] { "acc-1" });
        Family(200, NoCapExe, "acc-1", T0.AddMinutes(10));   // moi xuat hien khi cu con song
        m.Poll(); Assert.Equal(100, m.GetStatus("acc-1").Pid);   // cu con song: khong doi
        _probe.Procs.Remove(100); m.Poll();
        Assert.Equal(200, m.GetStatus("acc-1").Pid);
    }

    [Fact] public void Poll_NoSuccessorWithinWindow_StaysThenStopped()
    {
        var ev = new List<InstanceStatus>(); using var m = Mgr(ev);
        RunOld("acc-1", 100); m.AdoptRunning(new[] { "acc-1" });
        _probe.Procs.Remove(100);
        m.Poll(); Assert.Equal(InstanceState.Running, m.GetStatus("acc-1").State);
        _now = _now.AddSeconds(4.5); m.Poll(); Assert.Equal(InstanceState.Running, m.GetStatus("acc-1").State);
        _now = _now.AddSeconds(1); m.Poll(); Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-1").State);
    }

    [Fact] public void Poll_IgnoresLingeringUtilityChildren()
    {
        var ev = new List<InstanceStatus>(); using var m = Mgr(ev);
        RunOld("acc-1", 100); m.AdoptRunning(new[] { "acc-1" });
        _probe.Procs.Remove(100);
        Child(150, 100, NoCapExe, $"\"{NoCapExe}\" --type=utility --user-data-dir=\"{Ud("acc-1")}\"", T0);
        m.Poll(); _now = _now.AddSeconds(6); m.Poll();
        Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-1").State);
    }

    [Fact] public async Task Start_WithOrphanHoldingProfile_AdoptsWithoutLaunch()
    {
        var ev = new List<InstanceStatus>(); int launches = 0;
        using var m = Mgr(ev, _ => { launches++; throw new InvalidOperationException("launch"); });
        Directory.CreateDirectory(_p.ProfileDir("acc-1"));
        Family(200, NoCapExe, "acc-1", T0);   // mo coi: khong co mz.pid
        var st = await m.StartAsync("acc-1");
        Assert.Equal(0, launches);
        Assert.Equal(InstanceState.Running, st.State); Assert.Equal(200, st.Pid);
        Assert.Equal(200, PidRecord.TryRead(_p.PidFile("acc-1"))!.Pid);
    }

    [Fact] public void AdoptRunning_StalePidFile_ButSuccessorAlive_Adopts()
    {
        var ev = new List<InstanceStatus>(); using var m = Mgr(ev);
        Directory.CreateDirectory(_p.ProfileDir("acc-1"));
        PidRecord.Write(_p.PidFile("acc-1"), 100, T0);   // 100 da chet
        Family(200, NoCapExe, "acc-1", T0);
        Assert.Equal(new[] { "acc-1" }, m.AdoptRunning(new[] { "acc-1" }));
        Assert.Equal(200, m.GetStatus("acc-1").Pid);
    }

    [Fact] public void AdoptRunning_OtherAccountProcess_NotAdopted()
    {
        var ev = new List<InstanceStatus>(); using var m = Mgr(ev);
        Directory.CreateDirectory(_p.ProfileDir("acc-1")); Directory.CreateDirectory(_p.ProfileDir("acc-10"));
        Family(200, NoCapExe, "acc-10", T0);
        Assert.Equal(new[] { "acc-10" }, m.AdoptRunning(new[] { "acc-1", "acc-10" }));
        Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-1").State);
    }
}