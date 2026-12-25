#requires -Version 7
<#
.SYNOPSIS
    Appends the handbook timings of a client log to handbook-timings.csv, one row per measured value.
.DESCRIPTION
    Reads the [EBH-Timing] and [EBH-Page] lines (LogLoadTimings and LogPageTimings). Every world load in the log is one run. A run
    that is in the CSV already (same date and time) is left out, so reading a log twice adds nothing. README.md describes the columns.
    Nothing but the measured values, the game version and the number of mods is taken from the log.
.PARAMETER LogFile
    One or more client logs, oldest first.
.PARAMETER OutFile
    The CSV to append to (default: handbook-timings.csv next to this script).
.EXAMPLE
    pwsh docs/benchmarks/Add-HandbookTimings.ps1 -LogFile docs/benchmarks/raw/vanilla-client-main.log, docs/benchmarks/raw/ebh-client-main.log
#>
param(
    [Parameter(Mandatory)][string[]]$LogFile,
    [string]$OutFile = (Join-Path $PSScriptRoot 'handbook-timings.csv')
)

$ErrorActionPreference = 'Stop'
$columns = 'date', 'time', 'ebh_version', 'mode', 'cache', 'run', 'game_version', 'mods', 'handbook_stacks', 'metric', 'item', 'open_order', 'value', 'unit'
# Their ms= only says when the line was logged; the value is pages= (see tools/Get-LoadTimings.ps1).
$countOnly = 'reuse', 'rebuild', 'factory', 'constructed', 'valstacksRestored', 'valstacksFull', 'titlesCustom', 'titlesSeeded', 'titlesCached',
    'titlesFrames', 'recipesFrames', 'resume'
$noValue = 'v', 'mode', 'ebh', 'cache', 'metric', 'ms', 'sinceBuildMs', 'durMs', 'pages', 'src', 'state', 'end'

function Get-Fields([string]$text) {
    $fields = [ordered]@{}
    foreach ($token in $text.Split(' ', [StringSplitOptions]::RemoveEmptyEntries)) {
        $eq = $token.IndexOf('=')
        if ($eq -gt 0) { $fields[$token.Substring(0, $eq)] = $token.Substring($eq + 1) }
    }
    $fields
}

$runs = [Collections.Generic.List[object]]::new()
foreach ($file in $LogFile) {
    $game = $null; $mods = $null; $run = $null
    foreach ($line in Get-Content -LiteralPath $file) {
        if ($line -match 'Game Version: v(\S+)') { $game = $Matches[1] }
        elseif ($line -match 'Found (\d+) mods') { $mods = $Matches[1]; $run = $null }
        elseif ($line -match '^(\d\d)\.(\d\d)\.(\d{4}) (\S+) .*?\[EBH-Timing\] (v=1 .*)$') {
            $date = "$($Matches[3])-$($Matches[2])-$($Matches[1])"; $time = $Matches[4]
            $f = Get-Fields $Matches[5]
            if ($f.metric -eq 'levelFinalize') {
                $run = @{ Date = $date; Time = $time; Game = $game; Mods = $mods; Mode = $f.mode; Version = $f.ebh; Stacks = ''; Opened = 0
                    Rows = [Collections.Generic.List[object]]::new() }
                $runs.Add($run)
                continue
            }
            if (-not $run) { throw "$file : a timing line before the world was loaded: $line" }
            $run.Cache = $f.cache # The last line's is the final one.
            if ($f.metric -eq 'fingerprints') { $run.Stacks = $f.pages }
            $metric = $f.metric; $item = ''
            if ($metric -match '^foreignPass\.(.+)$') { $metric = 'foreignPass.mod'; $item = $Matches[1] }
            $values = [Collections.Generic.List[object]]::new()
            if ($metric -eq 'frames') { $values.Add(@('frames.window', $f.ms, 'ms')) }
            elseif ($metric -eq 'foreignPass.mod' -or $metric -in $countOnly) { }
            else { $values.Add(@($metric, $f.ms, 'ms')) }
            if ($f.Contains('durMs')) { $values.Add(@("$metric.duration", $f.durMs, 'ms')) }
            if ($f.Contains('pages') -and $f.pages -ne '-') { $values.Add(@("$metric.pages", $f.pages, 'count')) }
            foreach ($key in $f.Keys) {
                if ($key -in $noValue) { continue }
                $values.Add(@("$metric.$key", $f[$key], ($metric -eq 'frames' -and $key -in 'p50', 'p95', 'p99', 'max', 'first' ? 'ms' : 'count')))
            }
            foreach ($v in $values) { $run.Rows.Add(@($v[0], $item, '', $v[1], $v[2])) }
        }
        elseif ($line -match '\[EBH-Page\] (v=1 .*)$') {
            $f = Get-Fields $Matches[1]
            if (-not $run) { throw "$file : a page line before the world was loaded: $line" }
            $run.Opened++
            if (-not $run.Stacks) { $run.Stacks = $f.stacks } # Vanilla builds every page from the full list.
            foreach ($v in @('page.total', 'ms', 'ms'), @('page.build', 'build', 'ms'), @('page.layout', 'layout', 'ms'), @('page.draw', 'draw', 'ms'),
                @('page.other', 'other', 'ms'), @('page.components', 'components', 'count'), @('page.stacks', 'stacks', 'count')) {
                $run.Rows.Add(@($v[0], $f.page, $run.Opened, $f[$v[1]], $v[2]))
            }
        }
    }
}

$known = (Test-Path -LiteralPath $OutFile) ? @(Import-Csv -LiteralPath $OutFile) : @()
$out = [Collections.Generic.List[string]]::new()
if (-not $known) { $out.Add($columns -join ',') }
$last = @{}
foreach ($row in $known) { $last[$row.date] = [Math]::Max([int]$last[$row.date], [int]$row.run) }
$times = [Collections.Generic.HashSet[string]]::new([string[]]@($known | ForEach-Object { "$($_.date) $($_.time)" }))
foreach ($run in $runs) {
    if (-not $run.Rows.Count) { Write-Warning "$($run.Date) $($run.Time): nothing was measured, left out."; continue }
    if (-not $times.Add("$($run.Date) $($run.Time)")) { "$($run.Date) $($run.Time): in the file already, left out."; continue }
    $number = $last[$run.Date] = [int]$last[$run.Date] + 1
    foreach ($r in $run.Rows) {
        $cells = @($run.Date, $run.Time, $run.Version, $run.Mode, $run.Cache, $number, $run.Game, $run.Mods, $run.Stacks) + $r
        $out.Add((($cells | ForEach-Object { "$_" -match '[",]' ? '"' + "$_".Replace('"', '""') + '"' : "$_" }) -join ','))
    }
    "$($run.Date) $($run.Time): run $number, $($run.Mode), cache $($run.Cache), $($run.Opened) pages opened, $($run.Rows.Count) rows."
}
if ($out.Count) { [IO.File]::AppendAllText($OutFile, ($out -join "`r`n") + "`r`n", [Text.UTF8Encoding]::new($false)) }
