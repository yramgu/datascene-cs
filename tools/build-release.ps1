# Build a release of DataScene (.NET): test, publish the app and the command line self-contained into one folder,
# smoke-test the result, zip it, and write a size and startup report.
#
#   tools\build-release.ps1 [-SkipTests] [-Runs 5]
#
# Output in artifacts\:  DataScene-<version>-win-x64\ (the folder), DataScene-<version>-win-x64.zip,
# DataScene-<version>-release.md (the report). Fails (exit 1) when a test or a smoke check fails.
param([switch]$SkipTests, [int]$Runs = 5)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$appProj = Join-Path $root "src\DataScene.App\DataScene.App.csproj"
$cliProj = Join-Path $root "src\DataScene.Cli\DataScene.Cli.csproj"
$version = ([xml](Get-Content $appProj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$name = "DataScene-$version-win-x64"
$out = Join-Path $root "artifacts"
$dir = Join-Path $out $name
$zip = Join-Path $out "$name.zip"
$reportPath = Join-Path $out "DataScene-$version-release.md"
$work = Join-Path ([IO.Path]::GetTempPath()) ("ds_release_" + [guid]::NewGuid().ToString("N"))
$checks = [ordered]@{}

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Check($label, [bool]$ok, $detail = "") {
    $checks[$label] = @{ ok = $ok; detail = $detail }
    Write-Host ("  {0} {1}  {2}" -f ($(if ($ok) { "OK  " } else { "FAIL" })), $label, $detail)
}

# ---- tests ----
if (-not $SkipTests) {
    foreach ($t in "tests\DataScene.Core.Tests", "tests\DataScene.App.Tests") {
        Step "dotnet test $t"
        $log = dotnet test --project (Join-Path $root $t) 2>&1
        $summary = ($log | Select-String "total:|failed:|succeeded:") -join " "
        Check "tests: $t" ($LASTEXITCODE -eq 0) ($summary -replace "\s+", " ")
        if ($LASTEXITCODE -ne 0) { $log | Select-Object -Last 30 | Out-Host; throw "tests failed" }
    }
}

# ---- publish ----
Step "publish to $dir"
if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
if (Test-Path $zip) { Remove-Item -Force $zip }
dotnet publish $appProj -p:PublishProfile=win-x64 -p:PublishDir="$dir\" | Out-Host
if ($LASTEXITCODE -ne 0) { throw "publishing the app failed" }
# The command line next to it: the same runtime files (overwritten with identical copies), its own exe and dll.
dotnet publish $cliProj -c Release -r win-x64 --self-contained true -p:DebugType=none -o $dir | Out-Host
if ($LASTEXITCODE -ne 0) { throw "publishing the command line failed" }
# Both find plotly.js in wwwroot\ (HtmlExport falls back to it): drop the second copy.
$cliPlotly = Join-Path $dir "Resources\plotly.min.js"
if (Test-Path $cliPlotly) { Remove-Item -Recurse -Force (Join-Path $dir "Resources") }
Copy-Item (Join-Path $root "packaging\README.txt"), (Join-Path $root "packaging\THIRD-PARTY-NOTICES.txt") $dir

# ---- smoke tests ----
Step "smoke tests"
New-Item -ItemType Directory $work | Out-Null
$app = Join-Path $dir "DataScene.exe"
$cli = Join-Path $dir "datascene-cli.exe"
$demo = Join-Path $dir "Demo\demo.dplot"
Check "version resource" ((Get-Item $app).VersionInfo.ProductVersion -eq $version) (Get-Item $app).VersionInfo.ProductVersion

$exp = Join-Path $work "export"
$p = Start-Process $app -ArgumentList "--export-test", "`"$exp`"" -PassThru
if (-not $p.WaitForExit(120000)) { $p.Kill(); throw "the export test did not finish" }
$results = Get-Content (Join-Path $exp "export_test.json") -Raw | ConvertFrom-Json
foreach ($kind in "png", "svg", "pdf", "html-embed", "html-cdn") {
    $r = $results.$kind
    Check "app export $kind" ([bool]$r.ok) $(if ($r.ok) { "{0:N0} bytes" -f $r.bytes } else { $r.error })
}

$o = & $cli info $demo 2>&1
Check "cli info" ($LASTEXITCODE -eq 0 -and ($o -join "`n") -match "Plots:") ""
$o = & $cli report $demo -o (Join-Path $work "report.html") --tables 2>&1
Check "cli report" ($LASTEXITCODE -eq 0 -and (Test-Path (Join-Path $work "report.html"))) ""
$o = & $cli export $demo --plot p1 --out (Join-Path $work "html") 2>&1
$html = Get-ChildItem (Join-Path $work "html") -Filter *.html -ErrorAction SilentlyContinue | Select-Object -First 1
Check "cli export (plotly.js embedded)" ($LASTEXITCODE -eq 0 -and $html -and $html.Length -gt 4MB) $(if ($html) { "{0:N1} MB" -f ($html.Length / 1MB) } else { "no file" })

# ---- startup ----
Step "startup: 1 warm-up + $Runs runs"
$window = @(); $first = @()
for ($i = 0; $i -le $Runs; $i++) {
    $json = Join-Path $work "bench$i.json"
    $b = Start-Process $app -ArgumentList "--benchmark", "`"$json`"" -PassThru
    if (-not $b.WaitForExit(60000)) { $b.Kill(); throw "benchmark run $i timed out" }
    if ($i -eq 0) { continue }
    $m = (Get-Content $json -Raw | ConvertFrom-Json).marks
    $window += [double]$m.window_painted
    $first += [double]$m.first_plot
}
$info = (Get-Content (Join-Path $work "bench1.json") -Raw | ConvertFrom-Json).info
function Median([double[]]$v) { $s = $v | Sort-Object; if ($s.Count % 2) { $s[[int][math]::Floor($s.Count / 2)] } else { ($s[$s.Count / 2 - 1] + $s[$s.Count / 2]) / 2 } }
$medWindow = Median $window
$medFirst = Median $first
Write-Host ("  window {0:0.00} s, first plot {1:0.00} s" -f $medWindow, $medFirst)

# ---- zip and report ----
Step "zip"
Compress-Archive -Path "$dir\*" -DestinationPath $zip -CompressionLevel Optimal
$files = Get-ChildItem -Recurse -File $dir
$folderMB = ($files | Measure-Object Length -Sum).Sum / 1MB
$zipMB = (Get-Item $zip).Length / 1MB
Remove-Item -Recurse -Force $work

$failed = @($checks.Keys | Where-Object { -not $checks[$_].ok })
$lines = @(
    "# DataScene $version release build",
    "",
    "Built $(Get-Date -Format 'yyyy-MM-dd HH:mm') on $env:COMPUTERNAME. .NET runtime $($info.dotnet) (bundled), WebView2 $($info.webview2) (this PC).",
    "",
    "| | |", "|---|---|",
    "| Folder | ``$name\`` - $($files.Count) files - $('{0:N1}' -f $folderMB) MB |",
    "| Zip | ``$name.zip`` - $('{0:N1}' -f $zipMB) MB |",
    "| Startup (warm, median of $Runs, demo project) | window $('{0:0.00}' -f $medWindow) s - first plot $('{0:0.00}' -f $medFirst) s |",
    "| Result | $(if ($failed.Count) { "**$($failed.Count) check(s) failed**" } else { "all checks passed" }) |",
    "", "## Checks", ""
) + ($checks.Keys | ForEach-Object { "- $(if ($checks[$_].ok) { 'OK' } else { '**FAIL**' }) $_ $($checks[$_].detail)" })
$lines | Set-Content -Encoding utf8 $reportPath

Step "done"
Write-Host ("{0}: {1} files, folder {2:N1} MB, zip {3:N1} MB" -f $name, $files.Count, $folderMB, $zipMB)
Write-Host "report: $reportPath"
if ($failed.Count) { Write-Host "FAILED: $($failed -join ', ')" -ForegroundColor Red; exit 1 }
