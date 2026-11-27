# Warm startup of an app that supports --benchmark FILE (DataScene.exe here or the Python app's exe):
# one warm-up run, then -Runs measured runs; prints the median time to the window and to the first plot.
#   tools\bench-startup.ps1 -Exe artifacts\DataScene-1.0.0-win-x64\DataScene.exe [-Runs 5]
param(
    [Parameter(Mandatory)] [string]$Exe,
    [int]$Runs = 5
)

$ErrorActionPreference = "Stop"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("ds_bench_" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory $tmp | Out-Null

function Get-Median([double[]]$v) {
    $s = $v | Sort-Object
    if ($s.Count % 2) { $s[[int][math]::Floor($s.Count / 2)] } else { ($s[$s.Count / 2 - 1] + $s[$s.Count / 2]) / 2 }
}

$window = @(); $first = @()
for ($i = 0; $i -le $Runs; $i++) {
    $json = Join-Path $tmp "run$i.json"
    $p = Start-Process -FilePath $Exe -ArgumentList "--benchmark", "`"$json`"" -PassThru
    if (-not $p.WaitForExit(60000)) { $p.Kill(); throw "run $i timed out" }
    if ($i -eq 0) { continue }  # warm-up
    $m = (Get-Content $json -Raw | ConvertFrom-Json).marks
    # The C# app marks window_painted; the Python app marks window_shown and window_painted.
    $window += [double]$m.window_painted
    $first += [double]$m.first_plot
    "run {0}: window {1:0.00} s, first plot {2:0.00} s" -f $i, $m.window_painted, $m.first_plot
}
Remove-Item -Recurse -Force $tmp
"median of {0}: window {1:0.00} s, first plot {2:0.00} s" -f $Runs, (Get-Median $window), (Get-Median $first)
