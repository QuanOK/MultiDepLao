# Do CHI DOC (Get-Process/CIM/perf counter) app MultiDepLao dang chay va tung cay tien trinh Zalo/WebView2 theo tai khoan.
# Khong tat, khong khoi dong, khong mo file trong profile Zalo (chi doc mz.pid cua MultiDepLao).
#   powershell -NoProfile -File measure-live.ps1 -DurationSec 300 -IntervalSec 10 -OutDir <dir>
param(
    [int]$DurationSec = 300,
    [int]$IntervalSec = 10,
    [Parameter(Mandatory)][string]$OutDir,
    # Goc du lieu cua ban can do (ban portable thu: thu muc du lieu canh exe). Mac dinh: ban cai dat.
    [string]$DataRoot = (Join-Path $env:LOCALAPPDATA 'MultiDepLao'),
    # Khi co nhieu MultiDepLao.App cung chay (ban thu + ban dang dung): chon app co duong dan exe khop mau nay (-like).
    [string]$AppPathLike = '*'
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $OutDir | Out-Null
$dataRoot = $DataRoot

Add-Type -Namespace Perf -Name Native -MemberDefinition @'
[DllImport("kernel32.dll", SetLastError=true)] public static extern System.IntPtr OpenProcess(uint access, bool inherit, int pid);
[DllImport("kernel32.dll")] public static extern bool CloseHandle(System.IntPtr h);
[DllImport("user32.dll")] public static extern uint GetGuiResources(System.IntPtr h, uint flags);
'@
function Get-Gui([int]$procId) {
    $h = [Perf.Native]::OpenProcess(0x1000, $false, $procId)  # PROCESS_QUERY_LIMITED_INFORMATION
    if ($h -eq [IntPtr]::Zero) { return @(-1, -1) }
    try { return @([int][Perf.Native]::GetGuiResources($h, 0), [int][Perf.Native]::GetGuiResources($h, 1)) }
    finally { [void][Perf.Native]::CloseHandle($h) }
}

function Get-Groups {
    $all = @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, ExecutablePath)
    $byParent = @{}
    foreach ($p in $all) { $k = [int]$p.ParentProcessId; if (-not $byParent[$k]) { $byParent[$k] = @() }; $byParent[$k] += $p }
    function Tree([int]$root) {
        $res = @($root); $queue = @($root)
        while ($queue.Count) { $n = $queue[0]; $queue = @($queue | Select-Object -Skip 1)
            foreach ($c in @($byParent[$n])) { if ($c -and ($res -notcontains [int]$c.ProcessId)) { $res += [int]$c.ProcessId; $queue += [int]$c.ProcessId } } }
        $res
    }
    $groups = [ordered]@{}
    $app = $all | Where-Object { $_.Name -eq 'MultiDepLao.App.exe' -and $_.ExecutablePath -like $AppPathLike } | Select-Object -First 1
    $claimed = @{}
    if ($app) {
        $groups['app'] = @([int]$app.ProcessId); $claimed[[int]$app.ProcessId] = 1
        $wv = @($byParent[[int]$app.ProcessId] | Where-Object { $_.Name -eq 'msedgewebview2.exe' })
        $wvPids = @(); foreach ($w in $wv) { $wvPids += Tree ([int]$w.ProcessId) }
        if ($wvPids.Count) { $groups['app-webview2'] = $wvPids; foreach ($x in $wvPids) { $claimed[$x] = 1 } }
    }
    # tai khoan PC: goc = pid trong profiles\<id>\mz.pid (file cua MultiDepLao)
    $profiles = Join-Path $dataRoot 'profiles'
    if (Test-Path $profiles) {
        foreach ($d in Get-ChildItem $profiles -Directory) {
            $pf = Join-Path $d.FullName 'mz.pid'
            if (-not (Test-Path $pf)) { continue }
            $raw = (Get-Content -LiteralPath $pf -Raw).Trim()
            $procId = 0
            if ($raw -match '"pid"\s*:\s*(\d+)') { $procId = [int]$Matches[1] } elseif ($raw -match '^\d+$') { $procId = [int]$raw }
            $root = $all | Where-Object { [int]$_.ProcessId -eq $procId -and $_.Name -eq 'Zalo.exe' }
            if ($root) { $t = Tree $procId; $groups["pc:$($d.Name)"] = $t; foreach ($x in $t) { $claimed[$x] = 1 } }
        }
    }
    # Zalo ngoai app: chay tu ban cai goc (doi chung) / Zalo cua ban sao MultiDepLao ma khong co trong mz.pid (mo coi)
    $zal = $all | Where-Object { $_.Name -in @('Zalo.exe', 'ZaloCap.exe', 'ZaloCall.exe') -and -not $claimed[[int]$_.ProcessId] }
    foreach ($z in $zal) {
        if ($claimed[[int]$z.ProcessId]) { continue }  # da nam trong cay cua mot goc truoc do
        $parent = $all | Where-Object { [int]$_.ProcessId -eq [int]$z.ParentProcessId }
        if ($parent -and $parent.Name -eq 'Zalo.exe' -and -not $claimed[[int]$parent.ProcessId]) { continue } # khong phai goc
        $t = Tree ([int]$z.ProcessId)
        $kind = if ($z.ExecutablePath -like "$dataRoot*") { 'orphan-copy' } else { 'zalo-ngoai-app' }
        $groups["${kind}:$($z.ProcessId)"] = $t; foreach ($x in $t) { $claimed[$x] = 1 }
    }
    $groups
}

$perfNames = @{}
$samples = New-Object System.Collections.ArrayList
$cpuLast = @{}; $cpuAcc = @{}; $start = Get-Date; $prevT = $start
$n = [math]::Ceiling($DurationSec / $IntervalSec)
for ($i = 0; $i -le $n; $i++) {
    $t = Get-Date
    $groups = Get-Groups
    $wsPriv = @{}
    foreach ($c in Get-CimInstance Win32_PerfRawData_PerfProc_Process -Property IDProcess, WorkingSetPrivate) { $wsPriv[[int]$c.IDProcess] = [double]$c.WorkingSetPrivate }
    foreach ($g in $groups.Keys) {
        $ws = 0.0; $pr = 0.0; $wsp = 0.0; $h = 0; $th = 0; $cnt = 0; $gdi = 0; $usr = 0
        foreach ($procId in $groups[$g]) {
            $p = Get-Process -Id $procId -ErrorAction SilentlyContinue
            if (-not $p) { continue }
            $cnt++; $ws += $p.WorkingSet64; $pr += $p.PrivateMemorySize64; $h += $p.HandleCount; $th += $p.Threads.Count
            if ($wsPriv.ContainsKey($procId)) { $wsp += $wsPriv[$procId] }
            if ($g -eq 'app') { $gr = Get-Gui $procId; $gdi = $gr[0]; $usr = $gr[1] }
            $cpu = $p.TotalProcessorTime.TotalSeconds
            $key = "$g|$procId"
            if ($cpuLast.ContainsKey($key)) { $d = $cpu - $cpuLast[$key] }
            elseif ($i -gt 0 -and $p.StartTime -gt $prevT) { $d = $cpu } else { $d = 0 }
            $cpuLast[$key] = $cpu
            if ($i -gt 0) { $cpuAcc[$g] = [double]$cpuAcc[$g] + $d }
        }
        [void]$samples.Add([pscustomobject]@{ t = $t.ToString('HH:mm:ss'); group = $g; procs = $cnt; wsMB = [math]::Round($ws / 1MB, 1); privMB = [math]::Round($pr / 1MB, 1); wsPrivMB = [math]::Round($wsp / 1MB, 1); handles = $h; threads = $th; gdi = $gdi; user = $usr })
    }
    $prevT = $t
    if ($i -lt $n) { $sleep = $IntervalSec - ((Get-Date) - $t).TotalSeconds; if ($sleep -gt 0) { Start-Sleep -Milliseconds ([int]($sleep * 1000)) } }
}
$elapsed = ((Get-Date) - $start).TotalSeconds
$samples | Export-Csv -NoTypeInformation -Encoding UTF8 (Join-Path $OutDir 'samples.csv')
$cores = (Get-CimInstance Win32_Processor | Measure-Object NumberOfLogicalProcessors -Sum).Sum
$os = Get-CimInstance Win32_OperatingSystem
$summary = foreach ($grp in ($samples | Group-Object group)) {
    $r = $grp.Group
    [pscustomobject]@{
        group = $grp.Name; samples = $r.Count
        procsMax = ($r | Measure-Object procs -Maximum).Maximum
        wsPrivMB_avg = [math]::Round(($r | Measure-Object wsPrivMB -Average).Average, 0)
        wsMB_avg = [math]::Round(($r | Measure-Object wsMB -Average).Average, 0)
        privMB_avg = [math]::Round(($r | Measure-Object privMB -Average).Average, 0)
        privMB_max = [math]::Round(($r | Measure-Object privMB -Maximum).Maximum, 0)
        handles_avg = [math]::Round(($r | Measure-Object handles -Average).Average, 0)
        threads_avg = [math]::Round(($r | Measure-Object threads -Average).Average, 0)
        gdi_max = ($r | Measure-Object gdi -Maximum).Maximum; user_max = ($r | Measure-Object user -Maximum).Maximum
        cpuPct1Core = [math]::Round(100 * [double]$cpuAcc[$grp.Name] / $elapsed, 2)
        cpuPctTotal = [math]::Round(100 * [double]$cpuAcc[$grp.Name] / $elapsed / $cores, 2)
    }
}
$meta = [pscustomobject]@{ start = $start.ToString('s'); elapsedSec = [math]::Round($elapsed); cores = $cores
    ramTotalMB = [math]::Round($os.TotalVisibleMemorySize / 1KB); ramFreeMB_end = [math]::Round($os.FreePhysicalMemory / 1KB) }
$summary | Export-Csv -NoTypeInformation -Encoding UTF8 (Join-Path $OutDir 'summary.csv')
$meta | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $OutDir 'meta.json')
$meta | Format-List | Out-String
$summary | Format-Table -AutoSize | Out-String -Width 250
