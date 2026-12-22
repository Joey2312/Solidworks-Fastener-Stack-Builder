# BundleSite.ps1: copies the Fastener Stack Builder website into the add-in's web\ folder and splices in the bridge.
# The site folder is only read. Run it again whenever the site changes, then rebuild:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\BundleSite.ps1 [-Site <site folder>]
# The whole STEP library (the site's step\ folder, ~1.4 GB) is mirrored to step\: the add-in is fully offline.
# -Threaded: the same jc\ and std\ bolt files with modelled helical threads (fastener-cad make_site_library.py
# --thread modeled), laid over the site's smooth-shank bolts when the folder exists. The website keeps its own files.
param([string]$Site = (Join-Path $PSScriptRoot "..\..\fastener-stack-builder-deploy"),
      [string]$Threaded = (Join-Path $PSScriptRoot "..\..\fastener-step-threaded"),
      # the extra datasheet parts (jcx\), and the bolts that were still smooth, now threaded (OpenCAD\fasteners\addin.py)
      [string]$Library = (Join-Path $PSScriptRoot "..\..\OpenCAD\out\fasteners\addin"))
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$web = Join-Path $root "web"
$Site = (Resolve-Path $Site).Path

$html = [IO.File]::ReadAllText((Join-Path $Site "index.html"))
$Library = (Resolve-Path $Library).Path.TrimEnd("\")
$index = [IO.File]::ReadAllText((Join-Path $Library "jcx\index.json"))
$bridge = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "materials.js")).Replace("/*JCXDATA*/{}", $index) + [IO.File]::ReadAllText((Join-Path $PSScriptRoot "bridge.js"))

# The bridge goes inside the page's closure, just before the boot block, so it sees cur/state/STEPIDX and its
# renderOutput hook is in place before the first render. Every anchor must match exactly once, or the site changed
# in a way the bridge has not been checked against.
function Assert-Once([string]$text, [string]$anchor) {
    $n = ([regex]::Matches($text, [regex]::Escape($anchor))).Count
    if ($n -ne 1) { throw "Anchor found $n times (expected 1): $anchor. The site changed; check tools\bridge.js against it." }
}
$boot = "/* ======================= boot ======================= */"
foreach ($a in @($boot, "function renderOutput(){", "var STEPIDX=N;", "function jcPart(id,L){", "var cur=N,", "function stepName(dim,type,pn){",
        "function buildModel(st){", "function jcText(r){", "function stepLink(info){", "function renderInspector(){", "Lmin=lastNut.y+lastNut.h+3*p;")) { Assert-Once $html $a }
# a rivet nut needs the bolt through its body, a tapped spacer only about one diameter of it (def.reach in materials.js)
$html = $html.Replace("Lmin=lastNut.y+lastNut.h+3*p;", "Lmin=lastNut.y+lastNut.h+(lastNut.def.reach?lastNut.def.reach(i):0)+3*p;")
$html = $html.Replace($boot, $bridge + $boot)

if (Test-Path $web) { Remove-Item $web -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $web "fonts") | Out-Null
[IO.File]::WriteAllText((Join-Path $web "index.html"), $html, (New-Object Text.UTF8Encoding $false))
Copy-Item (Join-Path $Site "fonts\*.woff2") (Join-Path $web "fonts")
# Mirror, not copy: only changed files move, and files the site dropped are removed.
robocopy (Join-Path $Site "step") (Join-Path $root "step") /MIR /XD (Join-Path $root "step\jcx") /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy of the STEP library failed ($LASTEXITCODE)" }
$overlaid = 0
if (Test-Path $Threaded) {
    $Threaded = (Resolve-Path $Threaded).Path.TrimEnd("\")
    foreach ($cat in "jc", "std") {
        # only files the site also has: the site's index.json decides what the page offers
        foreach ($src in Get-ChildItem (Join-Path $Threaded $cat) -Recurse -Filter *.step -ErrorAction SilentlyContinue) {
            $dst = Join-Path $root ("step\" + $src.FullName.Substring($Threaded.Length + 1))
            if (Test-Path $dst) { Copy-Item $src.FullName $dst -Force; $overlaid++ }
        }
    }
}
robocopy (Join-Path $Library "jcx") (Join-Path $root "step\jcx") *.gz /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy of the extra library failed ($LASTEXITCODE)" }
$packed = 0
foreach ($cat in "jc", "std") {
    foreach ($src in Get-ChildItem (Join-Path $Library $cat) -Recurse -Filter *.step.gz -ErrorAction SilentlyContinue) {
        $dst = Join-Path $root ("step\" + $src.FullName.Substring($Library.Length + 1))
        $plain = $dst.Substring(0, $dst.Length - 3)
        if (Test-Path $plain) { Copy-Item $src.FullName $dst -Force; Remove-Item $plain; $packed++ }   # served and imported as x.step (SiteFiles.Unpack)
    }
}
Write-Host "$packed bolts that were smooth now have threads (from $Library)"
$global:LASTEXITCODE = 0
Write-Host ("bundled {0} -> {1} ({2} fonts, bridge {3} chars, {4} STEP library files, {5} bolts replaced by threaded ones)" -f $Site, $web, (Get-ChildItem (Join-Path $web "fonts")).Count, $bridge.Length, (Get-ChildItem (Join-Path $root "step") -Recurse -File).Count, $overlaid)
