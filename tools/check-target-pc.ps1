# Run on a target PC (no admin rights needed): can it run DataScene.NET (self-contained build)?
# The app brings its own .NET; it needs Windows 10 1809 or later and the WebView2 Runtime, not blocked by policy.
#   powershell -ExecutionPolicy Bypass -File check-target-pc.ps1

$ok = $true

# Windows 10 1809 (build 17763) or later: the app targets net10.0-windows10.0.17763.0
$os = [Environment]::OSVersion.Version
if ($os.Build -ge 17763) { "Windows: OK ($os)" } else { "Windows: TOO OLD ($os, needs build 17763 or later)"; $ok = $false }

# WebView2 Evergreen Runtime: per-machine or per-user registration
$guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
$keys = @("HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$guid",
          "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$guid",
          "HKCU:\Software\Microsoft\EdgeUpdate\Clients\$guid")
$wv = $keys | ForEach-Object { (Get-ItemProperty $_ -ErrorAction SilentlyContinue).pv } |
      Where-Object { $_ -and $_ -ne "0.0.0.0" } | Select-Object -First 1
if ($wv) { "WebView2 Runtime: OK ($wv)" } else { "WebView2 Runtime: MISSING"; $ok = $false }

# Group policy that could block or redirect WebView2
$policy = Get-ItemProperty "HKLM:\SOFTWARE\Policies\Microsoft\Edge\WebView2" -ErrorAction SilentlyContinue
if ($policy) { "WebView2 policies set by IT (check these):"; $policy | Format-List | Out-String } else { "WebView2 policies: none" }

# For information only: an installed .NET 10 Desktop Runtime is not needed by the self-contained build.
$desktop = foreach ($r in @("$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App")) {
    if (Test-Path $r) { Get-ChildItem $r -Directory | ForEach-Object Name }
}
".NET Desktop Runtime installed (not required): {0}" -f $(if ($desktop) { $desktop -join ', ' } else { 'none' })

if ($ok) { "RESULT: OK, DataScene.NET will run here." }
else { "RESULT: NOT READY, see above." }
