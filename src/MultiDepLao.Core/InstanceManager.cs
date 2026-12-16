using System.Collections.Concurrent;
using System.Diagnostics;

namespace MultiDepLao.Core;

public enum InstanceState { Stopped, Starting, Running, Stopping, Error }

public sealed record InstanceStatus(string Id, InstanceState State, int? Pid, string? Reason);

public enum StopOutcome { Stopped, AlreadyStopped, Refused, Failed }
public sealed record StopResult(StopOutcome Outcome, string? Reason);

/// <summary>Hook thoat em (tuy chon). Tra ve true neu da gui yeu cau dong.</summary>
public interface IGracefulCloser { bool TryClose(int pid); }

public sealed class InstanceManagerOptions
{
    public string ExeName { get; set; } = "Zalo.exe";
    public string Arguments { get; set; } = "";
    /// <summary>Thay cho ZaloInstall.EnsureNoCapCopyAsync (test tich hop).</summary>
    public Func<CancellationToken, Task<string>>? ExeResolver { get; set; }
    /// <summary>Id giu quyen chup man hinh (null = khong ai). Id nay chay tu zalo-cap\<id> thay vi nocap.</summary>
    public Func<string?>? CaptureOwner { get; set; }
    /// <summary>Thay cho ZaloInstall.EnsureCapCopyAsync (test).</summary>
    public Func<string, CancellationToken, Task<string>>? CapExeResolver { get; set; }
    /// <summary>Tra ve ly do neu dang co ZaloCap ngoai MultiDepLao (khi do chay nocap thay vi cap, de khong gay xung dot).</summary>
    public Func<string?>? CaptureGuard { get; set; }
    public TimeSpan GraceTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan KillWait { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan ReadyAfter { get; set; } = TimeSpan.FromSeconds(3);
    /// <summary>Sau khi PID trong mz.pid chet, doi toi da chung nay de tim ke nhiem (Zalo tu chay lai) truoc khi bao Stopped.</summary>
    public TimeSpan SuccessorWindow { get; set; } = DefaultSuccessorWindow;
    public static readonly TimeSpan DefaultSuccessorWindow = TimeSpan.FromSeconds(5);
    /// <summary>Dong ho (test). Mac dinh DateTime.UtcNow.</summary>
    public Func<DateTime>? Clock { get; set; }
    /// <summary>Bo tim ke nhiem (test). Null = tao mac dinh tu probe.</summary>
    public SuccessorFinder? Successors { get; set; }
    /// <summary>Tran cho Zalo cu nha ZaloData\lockfile truoc khi khoi chay (da thay ca ~2 phut).</summary>
    public TimeSpan LockWaitMax { get; set; } = DefaultLockWaitMax;
    public static readonly TimeSpan DefaultLockWaitMax = TimeSpan.FromSeconds(90);
    public TimeSpan LockWaitPoll { get; set; } = TimeSpan.FromMilliseconds(200);
    /// <summary>Kiem lockfile ton tai (chi File.Exists; test tiem duoc). Tham so la duong dan trong profile cua ta.</summary>
    public Func<string, bool>? LockFileExists { get; set; }
    /// <summary>Sau Stop, tran cho doi tuong tien trinh signaled (don xong) truoc khi bao Stopped.</summary>
    public TimeSpan ExitSettleMax { get; set; } = DefaultExitSettleMax;
    public static readonly TimeSpan DefaultExitSettleMax = TimeSpan.FromSeconds(15);
}

/// <summary>Phan InstanceManager ma CallOwnerService can (tach de test nhanh).</summary>
public interface IInstanceControl
{
    Task<InstanceStatus> StartAsync(string id, CancellationToken ct = default);
    Task<StopResult> StopAsync(string id, CancellationToken ct = default);
    bool IsRunning(string id);
    /// <summary>Cac instance dang song (Starting/Running/Stopping), cu nhat truoc.</summary>
    IReadOnlyList<string> RunningOldestFirst();
}

public enum ExeKind { NoCap, Cap }

public static class ExeSelector
{
    /// <summary>Cap chi khi id la chu quyen chup va khong co ZaloCap ngoai MultiDepLao (guardReason == null).</summary>
    public static ExeKind Choose(string id, string? captureOwner, string? guardReason) =>
        captureOwner != null && string.Equals(captureOwner, id, StringComparison.OrdinalIgnoreCase) && guardReason == null
            ? ExeKind.Cap : ExeKind.NoCap;
}

public sealed class InstanceManager : IDisposable, IInstanceControl
{
    private sealed class Entry
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public InstanceState State = InstanceState.Stopped;
        public int? Pid;
        public DateTime CreatedUtc;
        public DateTime StateSince = DateTime.UtcNow;
        public string? Reason;
        public DateTime? LostSince;   // luc phat hien PID trong mz.pid da chet (dang cho ke nhiem)
        public volatile CancellationTokenSource? LockWaitCts;   // != null khi StartAsync dang cho lockfile; StopAsync huy duoc
        public int StopStamp;   // tang moi lan StopAsync duoc goi; StartAsync thay doi so nay thi khong chay Zalo (nguoi dung da Ngu)
    }

    private string LockFilePath(string id) => Path.Combine(_paths.ProfileDir(id), "AppData", "Roaming", "ZaloData", "lockfile");
    private bool LockExists(string id)
    {
        try { var p = LockFilePath(id); return _opt.LockFileExists != null ? _opt.LockFileExists(p) : File.Exists(p); }
        catch { return false; }
    }

    private readonly AppPaths _paths;
    private readonly IProcessProbe _probe;
    private readonly SafetyGate _gate;
    private readonly ZaloInstall? _install;
    private readonly InstanceManagerOptions _opt;
    private readonly ILog _log;
    private readonly IGracefulCloser? _closer;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _monitorCts;
    private readonly SuccessorFinder _successors;
    private DateTime Now => _opt.Clock?.Invoke() ?? DateTime.UtcNow;

    public event Action<InstanceStatus>? StateChanged;

    /// <summary>true khi dong app: Stop khong cho Zalo don xong (ExitSettleMax), tranh dong app/tat may cham. Bat lai sau do
    /// van an toan nho StartAsync cho lockfile.</summary>
    public bool SkipExitSettle { get => _skipExitSettle; set => _skipExitSettle = value; }
    private volatile bool _skipExitSettle;

    public InstanceManager(AppPaths paths, IProcessProbe probe, SafetyGate gate, ZaloInstall? install,
        InstanceManagerOptions? options = null, ILog? log = null, IGracefulCloser? closer = null)
    {
        _paths = paths; _probe = probe; _gate = gate; _install = install;
        _opt = options ?? new InstanceManagerOptions();
        _log = log ?? NullLog.Instance; _closer = closer;
        _successors = _opt.Successors ?? new SuccessorFinder(paths, probe);
    }

    private Entry E(string id) { _paths.ProfileDir(id); return _entries.GetOrAdd(id, _ => new Entry()); }

    private void Set(string id, Entry e, InstanceState s, string? reason = null)
    {
        e.State = s; e.Reason = reason; e.StateSince = Now; e.LostSince = null;
        if (s is InstanceState.Stopped or InstanceState.Error) e.Pid = null;
        _log.Info($"{id}: {s}{(reason != null ? " - " + reason : "")}");
        StateChanged?.Invoke(new InstanceStatus(id, s, e.Pid, reason));
    }

    public InstanceStatus GetStatus(string id)
    {
        var e = E(id);
        return new InstanceStatus(id, e.State, e.Pid, e.Reason);
    }

    public IReadOnlyList<InstanceStatus> GetAll() =>
        _entries.Select(kv => new InstanceStatus(kv.Key, kv.Value.State, kv.Value.Pid, kv.Value.Reason)).ToList();

    public bool IsRunning(string id) =>
        _entries.TryGetValue(id, out var e) && e.State is InstanceState.Starting or InstanceState.Running or InstanceState.Stopping;

    public IReadOnlyList<string> RunningOldestFirst() =>
        _entries.Where(kv => kv.Value.State is InstanceState.Starting or InstanceState.Running or InstanceState.Stopping && kv.Value.Pid != null)
            .OrderBy(kv => kv.Value.CreatedUtc).Select(kv => kv.Key).ToList();

    public async Task<InstanceStatus> StartAsync(string id, CancellationToken ct = default)
    {
        var e = E(id);
        int stopStamp = Volatile.Read(ref e.StopStamp);
        await e.Gate.WaitAsync(ct);
        try
        {
            // Nguoi dung da Ngu (StopAsync goi) trong luc Start xep hang cho Gate: khong doi khoa, khong chay Zalo.
            if (Volatile.Read(ref e.StopStamp) != stopStamp)
            {
                _log.Info($"{id}: huy khoi chay vi nguoi dung da Ngu");
                Set(id, e, InstanceState.Stopped, "huy khi doi khoa");
                return GetStatus(id);
            }

            var v = _gate.Verify(id);
            if (v.Ok)
            {
                e.Pid = v.Instance!.Pid; e.CreatedUtc = v.Instance.CreatedUtc;
                if (e.State is not (InstanceState.Starting or InstanceState.Running)) Set(id, e, InstanceState.Running, "da chay san");
                return GetStatus(id);
            }

            // Con ban Zalo giu profile nay (mo coi / tu chay lai)? Nhan lai, khong chay ban thu hai (B2).
            if (TryAdoptSuccessor(id, e, 0, "Bat khi da co ban giu profile", null))
                return GetStatus(id);

            // Zalo cu vua tat con giu ZaloData\lockfile (doi tuong tien trinh chua don xong)? Cho nha khoa roi moi chay.
            if (LockExists(id))
            {
                Set(id, e, InstanceState.Starting, "doi Zalo cu nha khoa");
                LockWait waited;
                try { waited = await WaitLockReleasedAsync(id, e, stopStamp, ct); }
                catch (OperationCanceledException) { Set(id, e, InstanceState.Stopped, "huy"); throw; }
                if (waited == LockWait.Adopted) return GetStatus(id);
                if (waited == LockWait.Canceled) { Set(id, e, InstanceState.Stopped, "huy khi doi khoa"); return GetStatus(id); }
            }

            // Nguoi dung da Ngu (StopAsync goi) tu luc Start vao hang/doi khoa: khong chay Zalo nua.
            if (Volatile.Read(ref e.StopStamp) != stopStamp)
            {
                _log.Info($"{id}: huy khoi chay vi nguoi dung da Ngu");
                Set(id, e, InstanceState.Stopped, "huy khi doi khoa");
                return GetStatus(id);
            }

            Set(id, e, InstanceState.Starting);
            try
            {
                string? guard = _opt.CaptureGuard?.Invoke();
                var kind = ExeSelector.Choose(id, _opt.CaptureOwner?.Invoke(), guard);
                string exe;
                if (kind == ExeKind.NoCap && guard != null && _opt.CaptureOwner?.Invoke() is { } o && string.Equals(o, id, StringComparison.OrdinalIgnoreCase))
                    _log.Warn($"{id}: la chu quyen chup nhung {guard}; chay khong ZaloCap");
                if (kind == ExeKind.Cap)
                {
                    try
                    {
                        exe = _opt.CapExeResolver != null
                            ? await _opt.CapExeResolver(id, ct)
                            : await (_install ?? throw new InvalidOperationException("Thieu ZaloInstall")).EnsureCapCopyAsync(id, ct);
                        _log.Info($"{id}: chay tu ban sao co ZaloCap");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _log.Warn($"{id}: khong chuan bi duoc ban sao ZaloCap ({ex.Message}); chay khong ZaloCap");
                        kind = ExeKind.NoCap; exe = "";
                    }
                }
                else exe = "";
                if (kind == ExeKind.NoCap)
                    exe = _opt.ExeResolver != null
                        ? await _opt.ExeResolver(ct)
                        : await (_install ?? throw new InvalidOperationException("Thieu ZaloInstall")).EnsureNoCapCopyAsync(null, ct);
                var dir = _paths.ProfileDir(id);
                ChildEnvironment.EnsureDirectories(dir);
                var env = ChildEnvironment.Build(ChildEnvironment.FromCurrent(), dir);

                var psi = new ProcessStartInfo(exe, _opt.Arguments)
                {
                    WorkingDirectory = Path.GetDirectoryName(exe)!,
                    UseShellExecute = false,
                    CreateNoWindow = false,
                };
                psi.Environment.Clear();
                foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;

                int pid = await Task.Run(() => { using var p = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start tra ve null"); return p.Id; }, ct);
                var info = _probe.Get(pid);
                if (info == null) { Set(id, e, InstanceState.Error, "tien trinh thoat ngay khi khoi dong"); return GetStatus(id); }
                PidRecord.Write(_paths.PidFile(id), pid, info.CreatedUtc);
                e.Pid = pid; e.CreatedUtc = info.CreatedUtc;
                Set(id, e, InstanceState.Starting, $"pid {pid}");
            }
            catch (OperationCanceledException) { Set(id, e, InstanceState.Stopped, "huy"); throw; }
            catch (Exception ex)
            {
                _log.Error($"{id}: khoi dong loi: {ex.Message}");
                Set(id, e, InstanceState.Error, ex.Message);
            }
            return GetStatus(id);
        }
        finally { e.Gate.Release(); }
    }

    private enum LockWait { Released, TimedOut, Adopted, Canceled }

    private async Task<LockWait> WaitLockReleasedAsync(string id, Entry e, int stopStamp, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        e.LockWaitCts = cts;
        var sw = Stopwatch.StartNew();
        try
        {
            while (LockExists(id))
            {
                if (Volatile.Read(ref e.StopStamp) != stopStamp)
                {
                    _log.Info($"{id}: huy doi khoa sau {sw.Elapsed.TotalSeconds:0.0} s (nguoi dung Ngu)");
                    return LockWait.Canceled;
                }
                if (sw.Elapsed >= _opt.LockWaitMax)
                {
                    _log.Warn($"{id}: het tran {sw.Elapsed.TotalSeconds:0.0} s van con lockfile, van khoi chay");
                    return LockWait.TimedOut;
                }
                // Zalo cu hoa ra van song that (hoac tu chay lai)? Nhan lai, khong chay ban thu hai.
                if (TryAdoptSuccessor(id, e, 0, "Bat luc doi khoa: co ban giu profile", null))
                {
                    _log.Info($"{id}: dung doi khoa sau {sw.Elapsed.TotalSeconds:0.0} s (nhan lai ke nhiem)");
                    return LockWait.Adopted;
                }
                await Task.Delay(_opt.LockWaitPoll, cts.Token);
            }
            if (Volatile.Read(ref e.StopStamp) != stopStamp)
            {
                _log.Info($"{id}: huy doi khoa sau {sw.Elapsed.TotalSeconds:0.0} s (nguoi dung Ngu)");
                return LockWait.Canceled;
            }
            _log.Info($"{id}: lockfile da nha sau {sw.Elapsed.TotalSeconds:0.0} s");
            return LockWait.Released;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log.Info($"{id}: huy doi khoa sau {sw.Elapsed.TotalSeconds:0.0} s (nguoi dung Ngu)");
            return LockWait.Canceled;
        }
        finally { e.LockWaitCts = null; }
    }

    public async Task<StopResult> StopAsync(string id, CancellationToken ct = default)
    {
        var e = E(id);
        Interlocked.Increment(ref e.StopStamp);   // truoc khi huy cho khoa: Start vua thoat vong cho / chua gan cts van thay so doi
        try { e.LockWaitCts?.Cancel(); } catch (ObjectDisposedException) { }   // dang doi khoa trong Start: nha Gate som, khong chay Zalo
        await e.Gate.WaitAsync(ct);
        try
        {
            var v = _gate.Verify(id);
            if (!v.Ok)
            {
                if (v.Failure is VerifyFailure.NoPidFile or VerifyFailure.ProcessNotFound)
                {
                    if (TryAdoptSuccessor(id, e, 0, "Tat: PID cu da chet, co ban ke nhiem", null)) { v = _gate.Verify(id); if (v.Ok) goto verified; }
                    if (e.State != InstanceState.Stopped) Set(id, e, InstanceState.Stopped, "khong con tien trinh");
                    return new StopResult(StopOutcome.AlreadyStopped, v.Reason);
                }
                _log.Warn($"{id}: tu choi tat: {v.Reason}");
                return new StopResult(StopOutcome.Refused, v.Reason);
            }
            verified:
            var inst = v.Instance!;
            Set(id, e, InstanceState.Stopping);

            if (_closer != null)
            {
                bool sent = false;
                try { sent = _closer.TryClose(inst.Pid); } catch (Exception ex) { _log.Warn($"{id}: thoat em loi: {ex.Message}"); }
                if (sent && await WaitGone(inst, _opt.GraceTimeout, ct)) return await Finish(id, e, inst, ct);
            }

            // Kiem tra lai NGAY TRUOC khi buoc dung
            var v2 = _gate.Verify(id);
            if (!v2.Ok)
            {
                if (v2.Failure == VerifyFailure.ProcessNotFound) return await Finish(id, e, inst, ct);
                Set(id, e, InstanceState.Running, "tu choi tat: " + v2.Reason);
                return new StopResult(StopOutcome.Refused, v2.Reason);
            }
            _probe.KillTree(inst.Pid);
            if (await WaitGone(inst, _opt.KillWait, ct)) return await Finish(id, e, inst, ct);
            Set(id, e, InstanceState.Error, "khong tat duoc tien trinh");
            return new StopResult(StopOutcome.Failed, "khong tat duoc tien trinh");
        }
        catch (OperationCanceledException) when (e.State == InstanceState.Stopping)
        {
            // Huy giua luc cho tat/don: khong de ket Stopping. Chi doc lai trang thai that, khong tat them gi.
            var vc = _gate.Verify(id);
            if (vc.Ok) Set(id, e, InstanceState.Running, "huy khi tat");
            else
            {
                try { File.Delete(_paths.PidFile(id)); } catch { /* bo qua */ }
                Set(id, e, InstanceState.Stopped);
            }
            throw;
        }
        finally { e.Gate.Release(); }
    }

    /// <summary>
    /// Zalo sau WM_CLOSE co exit code ngay nhung con don 2-120 s (doi tuong tien trinh chua signaled, con giu lockfile).
    /// Giu Stopping toi khi signaled, toi da ExitSettleMax. Chi ap cho duong Stop (khong anh huong Poll/nhan lai ke nhiem).
    /// </summary>
    private async Task<StopResult> Finish(string id, Entry e, VerifiedInstance inst, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (!SkipExitSettle && !_probe.IsObjectSignaled(inst.Pid, inst.CreatedUtc))
        {
            if (sw.Elapsed >= _opt.ExitSettleMax)
            {
                _log.Warn($"{id}: pid {inst.Pid} co exit code nhung chua don xong sau {sw.Elapsed.TotalSeconds:0.0} s, van bao Stopped");
                break;
            }
            await Task.Delay(100, ct);
        }
        if (sw.ElapsedMilliseconds > 200) _log.Info($"{id}: doi tuong tien trinh pid {inst.Pid} signaled sau {sw.Elapsed.TotalSeconds:0.0} s");
        try { File.Delete(_paths.PidFile(id)); } catch { /* bo qua */ }
        Set(id, e, InstanceState.Stopped);
        return new StopResult(StopOutcome.Stopped, null);
    }

    private bool Alive(VerifiedInstance i)
    {
        var info = _probe.Get(i.Pid);
        return info != null && (info.CreatedUtc - i.CreatedUtc).Duration() <= SafetyGate.CreatedTolerance;
    }

    private async Task<bool> WaitGone(VerifiedInstance i, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (!Alive(i)) return true;
            if (sw.Elapsed >= timeout) return false;
            await Task.Delay(100, ct);
        }
    }

    /// <summary>Tang ttren bao tien trinh da hien cua so chinh.</summary>
    public void MarkWindowReady(string id)
    {
        if (_entries.TryGetValue(id, out var e) && e.State == InstanceState.Starting) Set(id, e, InstanceState.Running);
    }

    /// <summary>Nhan lai instance con song qua mz.pid. Khong id thi quet thu muc profiles.</summary>
    public IReadOnlyList<string> AdoptRunning(IEnumerable<string>? ids = null)
    {
        ids ??= Directory.Exists(_paths.ProfilesRoot)
            ? Directory.EnumerateDirectories(_paths.ProfilesRoot).Select(d => Path.GetFileName(d)).Where(AppPaths.IsValidId)
            : Array.Empty<string>();
        var adopted = new List<string>();
        IReadOnlyList<ProcessInfo>? all = null;
        foreach (var id in ids.ToList())
        {
            var e = E(id);
            if (e.State is InstanceState.Running or InstanceState.Starting or InstanceState.Stopping) continue;
            var v = _gate.Verify(id);
            if (!v.Ok)
            {
                // PID cu da chet / khong co mz.pid nhung Zalo cua ta con giu profile -> nhan lai
                all ??= _successors.Snapshot();
                if (all.Count > 0 && TryAdoptSuccessor(id, e, 0, "mo app: ban giu profile khong khop mz.pid", all)) adopted.Add(id);
                continue;
            }
            e.Pid = v.Instance!.Pid; e.CreatedUtc = v.Instance.CreatedUtc;
            Set(id, e, InstanceState.Running, "nhan lai");
            adopted.Add(id);
        }
        return adopted;
    }

    /// <summary>Tim ke nhiem va, neu thay, ghi mz.pid moi + giu trang thai + phat StateChanged (de Glue gan lai cua so).</summary>
    private bool TryAdoptSuccessor(string id, Entry e, int oldPid, string why, IReadOnlyList<ProcessInfo>? all)
    {
        ProcessInfo? s;
        try { s = all != null ? _successors.Find(id, all, oldPid) : _successors.Find(id, oldPid); }
        catch (Exception ex) { _log.Warn($"{id}: tim ke nhiem loi: {ex.Message}"); return false; }
        if (s == null) return false;
        try { PidRecord.Write(_paths.PidFile(id), s.Pid, s.CreatedUtc); }
        catch (Exception ex) { _log.Warn($"{id}: ghi mz.pid ke nhiem loi: {ex.Message}"); return false; }
        var state = e.State is InstanceState.Starting or InstanceState.Running ? e.State : InstanceState.Running;
        e.Pid = s.Pid; e.CreatedUtc = s.CreatedUtc;
        _log.Info($"{id}: nhan lai: pid {(oldPid > 0 ? oldPid.ToString() : "-")} -> {s.Pid}, ly do: {why}");
        Set(id, e, state, $"nhan lai pid {s.Pid}");
        return true;
    }

    /// <summary>Mot vong kiem tra: Starting -> Running sau ReadyAfter; phat hien instance tu chet.</summary>
    public void Poll()
    {
        foreach (var kv in _entries)
        {
            var id = kv.Key; var e = kv.Value;
            if (e.State is not (InstanceState.Starting or InstanceState.Running) || e.Pid is not int pid) continue;
            var info = _probe.Get(pid);
            bool alive = info != null && (info.CreatedUtc - e.CreatedUtc).Duration() <= SafetyGate.CreatedTolerance;
            var now = Now;
            var age = now - e.StateSince;
            if (!alive)
            {
                // Zalo co the tu chay lai voi PID goc moi (B1): tim ke nhiem truoc khi ket luan da thoat.
                if (TryAdoptSuccessor(id, e, pid, "PID cu da chet", null)) continue;
                if (e.State == InstanceState.Starting && age < _opt.ReadyAfter) { Set(id, e, InstanceState.Error, "thoat ngay khi khoi dong"); continue; }
                e.LostSince ??= now;
                if (now - e.LostSince.Value >= _opt.SuccessorWindow) Set(id, e, InstanceState.Stopped, "tien trinh da thoat");
            }
            else if (e.State == InstanceState.Starting && age >= _opt.ReadyAfter) Set(id, e, InstanceState.Running);
        }
    }

    public void StartMonitoring(TimeSpan? interval = null)
    {
        if (_monitorCts != null) return;
        var cts = _monitorCts = new CancellationTokenSource();
        var period = interval ?? TimeSpan.FromSeconds(1);
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(period);
            try { while (await timer.WaitForNextTickAsync(cts.Token)) { try { Poll(); } catch (Exception ex) { _log.Error("poll: " + ex.Message); } } }
            catch (OperationCanceledException) { }
        });
    }

    public void Dispose() { _monitorCts?.Cancel(); _monitorCts = null; }
}



