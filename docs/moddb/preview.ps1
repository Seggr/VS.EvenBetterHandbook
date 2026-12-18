#Requires -Version 7
<#
.SYNOPSIS
    Dev-only: renders description.html inside a mod-DB-like page so it can be checked in a browser.

.DESCRIPTION
    Writes preview.html next to this script: description.html's content inside a minimal page with
    the mod DB's light background, body text colour, a sans-serif font and a centred 960px column
    (the site's description width). The spoiler CSS is the site's own rules, and the script does
    exactly what the site's JS does: a click on a .spoiler-toggle toggles the class `expanded` on
    that toggle and nothing else. Spoilers start closed, as on the site.

    preview.html is a local check only and is git-ignored (docs/moddb/.gitignore). What you paste
    into the mod DB is description.html, never preview.html.

.PARAMETER Open
    Open the generated page in the default browser.

.PARAMETER Source
    The description file to render, relative to this script (default description.html).

.PARAMETER LocalShots
    Point each raw.githubusercontent.com screenshot URL at the same file under screenshots\, so the
    preview shows local images before they are pushed. Only preview.html changes; the source file
    keeps its URLs.
#>
param(
    [string]$Source = 'description.html',
    [switch]$Open,
    [switch]$LocalShots
)

$ErrorActionPreference = 'Stop'

$sourcePath = Join-Path $PSScriptRoot $Source
$target = Join-Path $PSScriptRoot 'preview.html'

if (-not (Test-Path -LiteralPath $sourcePath)) {
    Write-Error "$Source not found next to this script: $sourcePath"
    exit 1
}

$content = Get-Content -LiteralPath $sourcePath -Raw

if ($LocalShots) {
    $remote = 'https://raw.githubusercontent.com/Seggr/VS.EvenBetterHandbook/main/docs/moddb/screenshots/'
    $shotDir = Join-Path $PSScriptRoot 'screenshots'
    foreach ($m in [regex]::Matches($content, [regex]::Escape($remote) + '([^"]+)')) {
        if (-not (Test-Path -LiteralPath (Join-Path $shotDir $m.Groups[1].Value))) {
            Write-Warning "No local file for screenshots/$($m.Groups[1].Value)"
        }
    }
    $content = $content.Replace($remote, 'screenshots/')
}

$head = @'
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>EvenBetterHandbook - mod DB description preview</title>
<style>
body { margin: 0; background: hsl(42 100% 98%); color: #333; font-family: "Open Sans", "Segoe UI", Arial, sans-serif; font-size: 15px; }
.page { max-width: 960px; margin: 24px auto; padding: 0 16px; }
.spoiler { border: 1px solid gray; background-color: rgba(245, 245, 245, 0.6); border-radius: 5px; margin-top: 5px; margin-bottom: 5px; }
.spoiler-toggle::before { content: "\25BA"; vertical-align: bottom; }
.spoiler-toggle.expanded::before { content: "\25BC"; vertical-align: bottom; }
.spoiler-toggle { font-weight: bold; padding: 5px; font-size: 12px; cursor: pointer; user-select: none; }
.spoiler-text { padding: 5px; }
.spoiler-toggle:not(.expanded) ~ * { display: none; }
</style>
</head>
<body>
<div class="page">
'@

$tail = @'
</div>
<script>
document.addEventListener('click', function (e) {
  var toggle = e.target.closest('.spoiler-toggle');
  if (toggle) { toggle.classList.toggle('expanded'); }
});
</script>
</body>
</html>
'@

$page = $head + "`n" + $content + "`n" + $tail
[System.IO.File]::WriteAllText($target, $page, [System.Text.UTF8Encoding]::new($false))

$size = (Get-Item -LiteralPath $sourcePath).Length
Write-Host "Wrote $target ($Source is $size bytes)."

if ($Open) {
    Start-Process $target
}
