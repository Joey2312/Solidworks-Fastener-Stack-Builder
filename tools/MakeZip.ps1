# MakeZip.ps1
# Refreshes dist\ from the Release build (the add-in DLL, the WebView2 DLLs and loader, icons\ and the bundled site web\;
# install.cmd and uninstall.cmd are kept
# in dist\) and zips dist\ to FsbSolidWorksAddin.zip in the project folder, for copying to another PC.
# Build Release first (README section 2). If this PC runs the add-in from dist\, close SolidWorks first: the DLL is locked.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\MakeZip.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$release = Join-Path $root 'bin\x64\Release'
$dist = Join-Path $root 'dist'
$dll = Join-Path $release 'FsbSolidWorksAddin.dll'
if (-not (Test-Path $dll)) { throw "Build Release first: $dll not found" }
foreach ($f in 'install.cmd', 'uninstall.cmd') { if (-not (Test-Path (Join-Path $dist $f))) { throw "dist\$f is missing" } }

foreach ($d in 'icons', 'web') { if (Test-Path (Join-Path $dist $d)) { Remove-Item (Join-Path $dist $d) -Recurse -Force } }
foreach ($f in 'FsbSolidWorksAddin.dll', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll') {
    Copy-Item (Join-Path $release $f) $dist -Force
}
Copy-Item (Join-Path $release 'icons') (Join-Path $dist 'icons') -Recurse
Copy-Item (Join-Path $release 'web') (Join-Path $dist 'web') -Recurse
# The STEP library (~1.4 GB, from tools\BundleSite.ps1): mirrored, so a re-run only copies what changed.
if (-not (Test-Path (Join-Path $root 'step\index.json'))) { throw 'Run tools\BundleSite.ps1 first: step\ is missing' }
robocopy (Join-Path $root 'step') (Join-Path $dist 'step') /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy of the STEP library failed ($LASTEXITCODE)" }

# The add-in's own WebView2 Runtime 145 (Fixed Version): newer runtimes crash SolidWorks' built-in CEF browser.
robocopy (Join-Path $root 'lib\WebView2Runtime') (Join-Path $dist 'WebView2Runtime') /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy of the WebView2 runtime failed ($LASTEXITCODE)" }

# The SolidWorks interop DLLs must never ship: SolidWorks provides them.
$interop = @(Get-ChildItem $dist -Recurse -Filter 'SolidWorks.Interop.*')
if ($interop.Count -gt 0) { throw "interop DLLs found in dist: $($interop.Name -join ', ')" }

$zip = Join-Path $root 'FsbSolidWorksAddin.zip'
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem   # Compress-Archive is far too slow for 5,000+ files
[IO.Compression.ZipFile]::CreateFromDirectory($dist, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
Get-ChildItem $dist -File | ForEach-Object { '{0}  {1} bytes' -f $_.Name, $_.Length }
'step\  {0} files' -f (Get-ChildItem (Join-Path $dist 'step') -Recurse -File).Count
Write-Host "wrote $zip ($((Get-Item $zip).Length) bytes)"
