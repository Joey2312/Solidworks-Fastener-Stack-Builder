# Graph.ps1: rebuilds a graphify code graph of the add-in and the website's script, for finding your way around both.
# Needs graphify (https://github.com/Graphify-Labs/graphify) on PATH. AST only: no LLM, no API key, no cost.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\Graph.ps1
# Then, from the .graph\src folder:  graphify query "how is the bolt length chosen"   graphify explain "boltModel"
#                                    graphify path "TaskPaneHost.InsertClick()" "SwHelper.InsertStack()"   or open graphify-out\graph.html
# The corpus is a fresh copy in .graph\src: the add-in's C# files, tools\bridge.js, and the page script of web\index.html
# with its two large data tables (JCD, JCX: ~290 KB of part-number JSON) replaced by stubs.
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$graph = Join-Path $root ".graph"
$src = Join-Path $graph "src"
if (Test-Path $src) { Remove-Item $src -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $src "addin"), (Join-Path $src "site") | Out-Null
Copy-Item (Join-Path $root "*.cs") (Join-Path $src "addin")
Copy-Item (Join-Path $PSScriptRoot "bridge.js") (Join-Path $src "addin")

$html = [IO.File]::ReadAllText((Join-Path $root "web\index.html"))
$main = [regex]::Matches($html, '(?s)<script[^>]*>(.*?)</script>') | Sort-Object { $_.Groups[1].Length } | Select-Object -Last 1
$lines = $main.Groups[1].Value -split "`n" | ForEach-Object { if ($_.Length -gt 5000) { $_ -replace '=\s*/\*(\w+)\*/.*$', '= {}; /* $1 data stripped */' } else { $_ } }
[IO.File]::WriteAllLines((Join-Path $src "site\app.js"), $lines)

Push-Location $graph
try { graphify update src } finally { Pop-Location }
Write-Host "graph: $(Join-Path $src 'graphify-out') (run graphify query/explain/path from $src)"
