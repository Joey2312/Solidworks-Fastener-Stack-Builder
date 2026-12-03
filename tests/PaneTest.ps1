# PaneTest.ps1: builds tests\PaneTest.cs against the Release build and runs it, then checks the part frames against the
# STEP library (tests\frame_check.py). No SolidWorks and no internet needed; needs the WebView2 Runtime.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tests\PaneTest.ps1 -OutDir <folder> -RefAsm <net48 reference assemblies> [-Site <site folder>]
param(
    [Parameter(Mandatory = $true)][string]$OutDir,
    [Parameter(Mandatory = $true)][string]$RefAsm,
    [string]$Site = "",
    [string]$SwApiDir = "C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist"
)
$ErrorActionPreference = "Stop"
if (-not $Site) { $Site = Join-Path $PSScriptRoot "..\..\fastener-stack-builder-deploy" }
$root = Split-Path $PSScriptRoot -Parent
$rel = Join-Path $root "bin\x64\Release"
$bin = Join-Path $OutDir "bin"
if (Test-Path $bin) { Remove-Item $bin -Recurse -Force }
Copy-Item $rel $bin -Recurse
$csc = "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
$refs = @("mscorlib", "System", "System.Core", "System.Drawing", "System.Windows.Forms", "System.Web.Extensions") | ForEach-Object { "/r:" + (Join-Path $RefAsm "$_.dll") }
$refs += @("FsbSolidWorksAddin", "Microsoft.Web.WebView2.Core", "Microsoft.Web.WebView2.WinForms") | ForEach-Object { "/r:" + (Join-Path $bin "$_.dll") }
$refs += @("SolidWorks.Interop.sldworks", "SolidWorks.Interop.swpublished") | ForEach-Object { "/r:" + (Join-Path $SwApiDir "$_.dll") }
$exe = Join-Path $bin "PaneTest.exe"
& $csc /nologo /noconfig /nostdlib /target:winexe /platform:x64 "/out:$exe" @refs (Join-Path $PSScriptRoot "PaneTest.cs")
if ($LASTEXITCODE -ne 0) { throw "PaneTest.cs did not compile" }
$p = Start-Process (Join-Path $bin "PaneTest.exe") -ArgumentList "`"$OutDir`"", "`"$(Join-Path (Resolve-Path $Site) 'step')`"" -Wait -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $OutDir "pane.log")
Get-Content (Join-Path $OutDir "pane.log")
$code = $p.ExitCode
python -I (Join-Path $PSScriptRoot "frame_check.py") (Join-Path $OutDir "frames.json") (Join-Path $Site "step")
if ($LASTEXITCODE -ne 0) { $code = 1 }
exit $code
