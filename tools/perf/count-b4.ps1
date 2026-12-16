# CHI DOC. Dem cac dong "gianh cua so" (B4) trong app.log cua ban thu, theo loai, trong khoang thoi gian.
# -From/-To: 'yyyy-MM-dd HH:mm:ss' (mac dinh: toan bo). -Marks: file danh dau giai doan (moi dong
#   'yyyy-MM-dd HH:mm:ss.fff phase') -> dem rieng theo giai doan, kem so dong/phut.
# Chay: powershell -File count-b4.ps1 -Log app.log [-Marks marks.log] [-From ... -To ...]
param([Parameter(Mandatory)][string]$Log, [string]$Marks = '', [string]$From = '', [string]$To = '')
$cats = [ordered]@{
    'park (Zalo tu dua cua so an vao man hinh)' = '\[park\]'
    'forget (Zalo tu doi style)'                = '\[forget\]'
    'tu-hien-khi-an -> an lai'                  = 'tu hien khi dang an'
    'ep ve lai (w-1 -> w)'                      = 'ep ve lai'
    'keo ve (Zalo lech vi tri/kich thuoc)'      = 'keo ve'
    'Zalo bi an/minimized -> hien lai'          = 'Zalo bi (an|minimized) -> hien lai'
    'huy keo/doi kich thuoc (WM_CANCELMODE)'    = 'huy \(WM_CANCELMODE\)'
}
$lines = Get-Content $Log | Where-Object { $_.Length -gt 23 -and $_[4] -eq '-' }
function Ts($l) { [datetime]::ParseExact($l.Substring(0, 23), 'yyyy-MM-dd HH:mm:ss.fff', $null) }
function Count($ls) { $r = [ordered]@{}; foreach ($c in $cats.Keys) { $r[$c] = @($ls | Where-Object { $_ -match $cats[$c] }).Count }; $r }
$periods = @()
if ($Marks -ne '' -and (Test-Path $Marks)) {
    $m = @(Get-Content $Marks | Where-Object { $_.Length -gt 24 } | ForEach-Object { [pscustomobject]@{ t = Ts $_; name = $_.Substring(24).Trim() } })
    for ($i = 0; $i -lt $m.Count; $i++) {
        $end = if ($i + 1 -lt $m.Count) { $m[$i + 1].t } else { [datetime]::MaxValue }
        if ($m[$i].name -eq 'end') { continue }
        $periods += [pscustomobject]@{ name = $m[$i].name; s = $m[$i].t; e = $end }
    }
} else {
    $s = if ($From) { [datetime]$From } else { [datetime]::MinValue }; $e = if ($To) { [datetime]$To } else { [datetime]::MaxValue }
    $periods += [pscustomobject]@{ name = 'all'; s = $s; e = $e }
}
foreach ($p in $periods) {
    $ls = @($lines | Where-Object { $t = Ts $_; $t -ge $p.s -and $t -lt $p.e })
    $mins = 1.0
    if ($p.e -ne [datetime]::MaxValue -and $p.s -ne [datetime]::MinValue) { $mins = [Math]::Max(0.0167, ($p.e - $p.s).TotalMinutes) }
    elseif ($ls.Count -gt 1) { $mins = [Math]::Max(0.0167, ((Ts $ls[-1]) - (Ts $ls[0])).TotalMinutes) }
    $c = Count $ls; $tot = ($c.Values | Measure-Object -Sum).Sum
    "{0}: {1:N1} phut, tong B4={2} ({3:N1}/phut) :: {4}" -f $p.name, $mins, $tot, ($tot / $mins), (($c.GetEnumerator() | Where-Object { $_.Value -gt 0 } | ForEach-Object { "$($_.Key.Split(' ')[0])=$($_.Value)" }) -join ', ')
}
