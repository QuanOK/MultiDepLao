using System.Collections.Concurrent;
using System.Diagnostics;
using MultiDepLao.Core;

namespace MultiDepLao.Tests;

/// <summary>B2: Bat sau Ngu - doi Zalo cu nha ZaloData\lockfile; Stop cho doi tuong tien trinh signaled.</summary>
public class LockWaitTests
{
    private sealed class ListLog : ILog
    {
        public ConcurrentQueue<string> Infos = new(), Warns = new();
        public void Info(string m) => Infos.Enqueue(m);
        public void Warn(string m) => Warns.Enqueue(m);
        public void Error(string m) { }
    }

    private sealed class SignalProbe : IProcessProbe
    {
        public Dictionary<int, ProcessInfo> Procs { get; } = new();
        public volatile bool Signaled = true;
        public ProcessInfo? Get(int pid) => Procs.TryGetValue(pid, out var p) ? p : null;
        public void KillTree(int pid) => Procs.Remove(pid);
        public IReadOnlyList<ProcessInfo> ListByName(string exeName, Func<string, bool> exeFilter) =>
            Procs.Values.Where(p => string.Equals(p.Name, exeName, StringComparison.OrdinalIgnoreCase) && p.ExePath != null && exeFilter(p.ExePath)).ToList();
        public bool IsObjectSignaled(int pid) => Signaled;
    }

    private sealed class Env : IDisposable
    {
        public TempRoot T = new(); public AppPaths P; public string Exe; public ListLog Log = new();
        public int Launches; public List<string> Checked = new(); public List<InstanceStatus> Events = new();
        public WinProcessProbe Real = new();
        public Env()
        {
            P = T.Paths;
            var dir = Path.Combine(P.NoCapRoot, "Zalo-1.0.0"); Directory.CreateDirectory(dir);
            Exe = Path.Combine(dir, "cmd.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Exe);
        }
        public InstanceManager Mgr(Func<string, bool> lockExists, TimeSpan max, IProcessProbe? probe = null, SuccessorFinder? succ = null)
        {
            var pr = probe ?? Real;
            var m = new InstanceManager(P, pr, new SafetyGate(P, pr, "cmd.exe"), null, new InstanceManagerOptions
            {
                ExeName = "cmd.exe", Arguments = "/c ping -n 40 127.0.0.1 >nul",
                ExeResolver = _ => { Interlocked.Increment(ref Launches); return Task.FromResult(Exe); },
                ReadyAfter = TimeSpan.FromMilliseconds(300), SuccessorWindow = TimeSpan.Zero,
                LockWaitMax = max, LockWaitPoll = TimeSpan.FromMilliseconds(10),
                LockFileExists = p => { lock (Checked) Checked.Add(p); return lockExists(p); },
                Successors = succ,
            }, Log);
            m.StateChanged += Events.Add;
            return m;
        }
        public void Dispose()
        {
            foreach (var d in Directory.Exists(P.ProfilesRoot) ? Directory.GetDirectories(P.ProfilesRoot) : Array.Empty<string>())
            {
                var r = PidRecord.TryRead(P.PidFile(Path.GetFileName(d)));
                if (r != null && Real.Get(r.Pid)?.ExePath?.StartsWith(P.NoCapRoot, StringComparison.OrdinalIgnoreCase) == true) Real.KillTree(r.Pid);
            }
            T.Dispose();
        }
    }

    [Fact]
    public async Task LockPresent_Waits_ThenLaunchesWhenGone()
    {
        using var e = new Env(); int calls = 0;
        using var m = e.Mgr(_ => Interlocked.Increment(ref calls) <= 6, TimeSpan.FromSeconds(30));
        var st = await m.StartAsync("acc-01");
        Assert.Equal(1, e.Launches);
        Assert.Equal(InstanceState.Starting, st.State); Assert.NotNull(st.Pid);
        Assert.Contains(e.Events, s => s.State == InstanceState.Starting && s.Reason == "doi Zalo cu nha khoa" && s.Pid == null);
        Assert.Empty(e.Log.Warns);
    }

    [Fact]
    public async Task LockNeverGoes_TimesOut_LaunchesAndWarns()
    {
        using var e = new Env();
        using var m = e.Mgr(_ => true, TimeSpan.FromMilliseconds(150));
        var sw = Stopwatch.StartNew();
        var st = await m.StartAsync("acc-01");
        Assert.True(sw.ElapsedMilliseconds >= 140);
        Assert.Equal(1, e.Launches); Assert.NotNull(st.Pid);
        Assert.Contains(e.Log.Warns, w => w.Contains("het tran"));
    }

    [Fact]
    public async Task NoLock_LaunchesImmediately_NoWaitState()
    {
        using var e = new Env();
        using var m = e.Mgr(_ => false, TimeSpan.FromSeconds(30));
        await m.StartAsync("acc-01");
        Assert.Equal(1, e.Launches);
        Assert.DoesNotContain(e.Events, s => s.Reason == "doi Zalo cu nha khoa");
    }

    [Fact]
    public async Task LockPath_OnlyInsideOwnProfile()
    {
        using var e = new Env();
        using var m = e.Mgr(_ => false, TimeSpan.FromSeconds(1));
        await m.StartAsync("acc-01");
        var profile = e.P.ProfileDir("acc-01");
        Assert.NotEmpty(e.Checked);
        Assert.All(e.Checked, p =>
        {
            Assert.True(AppPaths.IsUnder(p, profile));
            Assert.EndsWith(Path.Combine("ZaloData", "lockfile"), p);
        });
        var appdata = Environment.GetEnvironmentVariable("APPDATA");
        if (!string.IsNullOrEmpty(appdata)) Assert.All(e.Checked, p => Assert.False(AppPaths.IsUnder(p, appdata)));
    }

    [Fact]
    public async Task SuccessorAppearsWhileWaiting_IsAdopted_NoLaunch()
    {
        using var e = new Env(); var fake = new SignalProbe();
        var profile = e.P.ProfileDir("acc-01"); Directory.CreateDirectory(profile);
        var zexe = Path.Combine(e.P.NoCapRoot, "Zalo-1.0.0", "Zalo.exe");
        var born = DateTime.UtcNow;
        int calls = 0;
        var succ = new SuccessorFinder(e.P, fake, _ => true);
        using var m = e.Mgr(_ =>
        {
            if (Interlocked.Increment(ref calls) == 4)
            {
                fake.Procs[700] = new ProcessInfo(700, "Zalo.exe", zexe, born, "\"" + zexe + "\"", 1);
                fake.Procs[701] = new ProcessInfo(701, "Zalo.exe", zexe, born, "\"" + zexe + "\" --type=renderer --user-data-dir=\"" + Path.Combine(profile, "x") + "\"", 700);
            }
            return true;
        }, TimeSpan.FromSeconds(30), fake, succ);
        var st = await m.StartAsync("acc-01");
        Assert.Equal(0, e.Launches);
        Assert.Equal(700, st.Pid);
        Assert.Equal(700, PidRecord.TryRead(e.P.PidFile("acc-01"))!.Pid);
    }

    [Fact]
    public async Task Sleep_DuringLockWait_CancelsWithoutLaunch()
    {
        using var e = new Env();
        using var m = e.Mgr(_ => true, TimeSpan.FromSeconds(30));
        var start = m.StartAsync("acc-01");
        await Task.Delay(100);
        var stop = await m.StopAsync("acc-01");
        var st = await start;
        Assert.Equal(0, e.Launches);
        Assert.Equal(InstanceState.Stopped, st.State);
        Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-01").State);
        Assert.Equal(StopOutcome.AlreadyStopped, stop.Outcome);
    }

    [Fact]
    public async Task Stop_ExitCodeButNotSignaled_StaysStoppingUntilSignaled()
    {
        using var e = new Env(); var fake = new SignalProbe { Signaled = false };
        var created = DateTime.UtcNow;
        Directory.CreateDirectory(e.P.ProfileDir("acc-01"));
        fake.Procs[500] = new ProcessInfo(500, "Zalo.exe", Path.Combine(e.P.NoCapRoot, "Zalo-1", "Zalo.exe"), created);
        PidRecord.Write(e.P.PidFile("acc-01"), 500, created);
        using var m = new InstanceManager(e.P, fake, new SafetyGate(e.P, fake), null,
            new InstanceManagerOptions { ExitSettleMax = TimeSpan.FromSeconds(10) }, null, new RemovingCloser(fake));
        var stop = m.StopAsync("acc-01");
        await Task.Delay(500);
        Assert.False(stop.IsCompleted);                       // Get() = null (exit code co) nhung chua signaled
        Assert.Equal(InstanceState.Stopping, m.GetStatus("acc-01").State);
        fake.Signaled = true;
        var r = await stop;
        Assert.Equal(StopOutcome.Stopped, r.Outcome);
        Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-01").State);
    }

    [Fact]
    public async Task Stop_NeverSignaled_StopsAtCeilingAndWarns()
    {
        using var e = new Env(); var fake = new SignalProbe { Signaled = false };
        var created = DateTime.UtcNow;
        Directory.CreateDirectory(e.P.ProfileDir("acc-01"));
        fake.Procs[500] = new ProcessInfo(500, "Zalo.exe", Path.Combine(e.P.NoCapRoot, "Zalo-1", "Zalo.exe"), created);
        PidRecord.Write(e.P.PidFile("acc-01"), 500, created);
        using var m = new InstanceManager(e.P, fake, new SafetyGate(e.P, fake), null,
            new InstanceManagerOptions { ExitSettleMax = TimeSpan.FromMilliseconds(300) }, e.Log, new RemovingCloser(fake));
        var r = await m.StopAsync("acc-01");
        Assert.Equal(StopOutcome.Stopped, r.Outcome);
        Assert.Contains(e.Log.Warns, w => w.Contains("chua don xong"));
    }

    private sealed class RemovingCloser : IGracefulCloser
    {
        private readonly SignalProbe _p; public RemovingCloser(SignalProbe p) => _p = p;
        public bool TryClose(int pid) { _p.Procs.Remove(pid); return true; }
    }

    private sealed class ReplacingCloser : IGracefulCloser
    {
        private readonly SignalProbe _p; private readonly ProcessInfo _replacement;
        public ReplacingCloser(SignalProbe p, ProcessInfo replacement) { _p = p; _replacement = replacement; }
        public bool TryClose(int pid) { _p.Procs[pid] = _replacement; return true; }
    }

    private sealed class NoopCloser : IGracefulCloser { public bool TryClose(int pid) => true; }

    [Fact]
    public async Task ExternalCancel_DuringLockWait_LeavesStopped_NotStuckStarting()
    {
        using var e = new Env();
        using var m = e.Mgr(_ => true, TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource();
        var start = m.StartAsync("acc-01", cts.Token);
        await Task.Delay(100);
        Assert.Equal(InstanceState.Starting, m.GetStatus("acc-01").State);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(0, e.Launches);
        Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-01").State);
        Assert.Null(m.GetStatus("acc-01").Pid);
    }

    [Fact]
    public async Task Sleep_WhileStartQueuedBehindLockWait_QueuedStartDoesNotLaunch()
    {
        using var e = new Env();
        using var m = e.Mgr(_ => true, TimeSpan.FromSeconds(30));
        var sw = Stopwatch.StartNew();
        var first = m.StartAsync("acc-01");
        await Task.Delay(100);
        var second = m.StartAsync("acc-01");   // xep hang sau cho khoa (cung Gate)
        await Task.Delay(50);
        await m.StopAsync("acc-01");
        await first; var st2 = await second;
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"mat {sw.Elapsed.TotalSeconds:0.0} s (bi treo doi khoa?)");
        Assert.Equal(0, e.Launches);
        Assert.Equal(InstanceState.Stopped, st2.State);
        Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-01").State);
    }

    [Fact]
    public async Task StartAfterCompletedStop_StillLaunches()
    {
        using var e = new Env();
        using var m = e.Mgr(_ => false, TimeSpan.FromSeconds(30));
        await m.StopAsync("acc-01");
        var st = await m.StartAsync("acc-01");
        Assert.Equal(1, e.Launches); Assert.NotNull(st.Pid);
    }

    [Fact]
    public async Task Stop_CancelledWhileWaitingGrace_ProcessAlive_NotStuckStopping()
    {
        using var e = new Env(); var fake = new SignalProbe();
        var created = DateTime.UtcNow;
        Directory.CreateDirectory(e.P.ProfileDir("acc-01"));
        fake.Procs[500] = new ProcessInfo(500, "Zalo.exe", Path.Combine(e.P.NoCapRoot, "Zalo-1", "Zalo.exe"), created);
        PidRecord.Write(e.P.PidFile("acc-01"), 500, created);
        using var m = new InstanceManager(e.P, fake, new SafetyGate(e.P, fake), null,
            new InstanceManagerOptions { GraceTimeout = TimeSpan.FromSeconds(20) }, null, new NoopCloser());
        using var cts = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => m.StopAsync("acc-01", cts.Token));
        Assert.Equal(InstanceState.Running, m.GetStatus("acc-01").State);   // khong tat them gi
        Assert.True(fake.Procs.ContainsKey(500));
    }

    [Fact]
    public async Task Stop_CancelledWhileWaitingSignaled_ProcessGone_FinishesStopped_PidFileRemoved()
    {
        using var e = new Env(); var fake = new SignalProbe { Signaled = false };
        var created = DateTime.UtcNow;
        Directory.CreateDirectory(e.P.ProfileDir("acc-01"));
        fake.Procs[500] = new ProcessInfo(500, "Zalo.exe", Path.Combine(e.P.NoCapRoot, "Zalo-1", "Zalo.exe"), created);
        PidRecord.Write(e.P.PidFile("acc-01"), 500, created);
        using var m = new InstanceManager(e.P, fake, new SafetyGate(e.P, fake), null,
            new InstanceManagerOptions { ExitSettleMax = TimeSpan.FromSeconds(20) }, null, new RemovingCloser(fake));
        using var cts = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => m.StopAsync("acc-01", cts.Token));
        Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-01").State);
        Assert.False(File.Exists(e.P.PidFile("acc-01")));
    }

    [Theory]
    [InlineData(true)]    // PID tai dung boi Zalo.exe khac thoi diem tao -> IdentityMismatch
    [InlineData(false)]   // PID tai dung boi exe khac -> WrongExe
    public async Task Stop_CancelledWhileStopping_PidReused_StopsAndRemovesPidFile_DoesNotKill(bool sameExe)
    {
        using var e = new Env(); var fake = new SignalProbe { Signaled = false };
        var created = DateTime.UtcNow;
        var zaloExe = Path.Combine(e.P.NoCapRoot, "Zalo-1", "Zalo.exe");
        Directory.CreateDirectory(e.P.ProfileDir("acc-01"));
        fake.Procs[500] = new ProcessInfo(500, "Zalo.exe", zaloExe, created);
        PidRecord.Write(e.P.PidFile("acc-01"), 500, created);
        var reused = sameExe
            ? new ProcessInfo(500, "Zalo.exe", zaloExe, created.AddMinutes(5))
            : new ProcessInfo(500, "notepad.exe", @"C:\Windows\System32\notepad.exe", created.AddMinutes(5));
        using var m = new InstanceManager(e.P, fake, new SafetyGate(e.P, fake), null,
            new InstanceManagerOptions { GraceTimeout = TimeSpan.FromSeconds(20), ExitSettleMax = TimeSpan.FromSeconds(20) },
            null, new ReplacingCloser(fake, reused));
        using var cts = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => m.StopAsync("acc-01", cts.Token));
        Assert.Equal(InstanceState.Stopped, m.GetStatus("acc-01").State);
        Assert.False(File.Exists(e.P.PidFile("acc-01")));
        Assert.True(fake.Procs.ContainsKey(500));   // khong tat tien trinh khac tai dung PID
    }

    [Fact]
    public void IsObjectSignaled_PidReused_DifferentCreationTime_TreatedAsGone()
    {
        var probe = new WinProcessProbe();
        int pid = Environment.ProcessId;
        var real = probe.Get(pid)!.CreatedUtc;
        Assert.False(probe.IsObjectSignaled(pid, real));                       // chinh tien trinh nay: con song, chua signaled
        Assert.True(probe.IsObjectSignaled(pid, real.AddMinutes(-5)));         // PID tai dung: khong phai tien trinh cu
    }

    [Fact]
    public void RestartPolicy_MaxRetriesParameter()
    {
        Assert.True(RestartPolicy.ShouldRetry(InstanceState.Error, "tien trinh thoat ngay khi khoi dong", 1, 2));
        Assert.False(RestartPolicy.ShouldRetry(InstanceState.Error, "tien trinh thoat ngay khi khoi dong", 2, 2));
        Assert.False(RestartPolicy.ShouldRetry(InstanceState.Error, "tien trinh thoat ngay khi khoi dong", 1));
    }
}
