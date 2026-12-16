# CHI DOC. Tom tat CSV cua measure-lag.ps1: theo (phase, target) -> n, p50, p99, max (ms), so mau > 200 ms, so lan timeout.
# Chay: powershell -File summarize-lag.ps1 -Csv lag.csv [-Threshold 200]
param([Parameter(Mandatory)][string]$Csv, [double]$Threshold = 200)
function Pct($sorted, [double]$p) {
    if ($sorted.Count -eq 0) { return 0 }
    $i = [Math]::Min($sorted.Count - 1, [Math]::Max(0, [int][Math]::Ceiling($p * $sorted.Count) - 1))
    $sorted[$i]
}
$rows = Import-Csv $Csv
$rows | Group-Object phase, target | ForEach-Object {
    $lat = @($_.Group | ForEach-Object { [double]$_.lat_ms } | Sort-Object)
    $first = $_.Group[0]
    [pscustomobject]@{
        phase = $first.phase; target = $first.target; n = $lat.Count
        p50 = [Math]::Round((Pct $lat 0.5), 1); p99 = [Math]::Round((Pct $lat 0.99), 1); max = [Math]::Round($lat[-1], 1)
        over = @($lat | Where-Object { $_ -gt $Threshold }).Count
        timeouts = @($_.Group | Where-Object { $_.ok -eq '0' }).Count
    }
} | Sort-Object phase, target | Format-Table -AutoSize
