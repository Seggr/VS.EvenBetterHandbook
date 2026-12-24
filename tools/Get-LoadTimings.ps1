#requires -Version 7
<#
.SYNOPSIS
    Collects the handbook load timings ([EBH-Timing] lines) from Vintage Story client logs into a CSV and prints a summary.

.DESCRIPTION
    EvenBetterHandbook writes [EBH-Timing] lines to client-main.log when its config (ModConfig/evenbetterhandbook.json) has
    "LogLoadTimings": true - with "Enabled": true it measures its own handbook build (mode=ebh), with "Enabled": false the
    unmodified vanilla handbook (mode=vanilla). Format (v=1, one metric per line, ms since the world's LevelFinalize):

        [EBH-Timing] v=1 mode=vanilla|ebh ebh=<version> cache=cold|warm|resumed|off|pending metric=<name> ms=<n> sinceBuildMs=<n|-> pages=<n|-> [durMs=<n>] [src=<token>]
        [EBH-Timing] v=1 mode=.. ebh=.. cache=.. metric=frames ms=<window> count=.. p50=.. p95=.. p99=.. max=.. over33=.. over50=.. first=.. end=..

    Every client-main.log (the current one and, by default, every Logs\Archive\<folder>\client-main.log) is scanned. A run starts at
    each metric=levelFinalize line (one per world load; a log with several world loads gives several runs, labelled <session>#2, ...).
    One CSV row per run: the last value of every metric, the frame stats, and the run's cache state (from its last line: the cache
    state is only final once the cache load ended; resumed: the build went on from what one that was left before its end had saved, so
    its times are neither those of a cold nor of a warm start). The handbook cache's counts are columns of their own: fingerprintsPages (stacks
    fingerprinted; the fingerprints metric is the time they were done), reusePages and rebuildPages (item pages whose cached entry is
    unchanged / that are built from scratch), factoryPages and constructedPages (item pages made from the cache without vanilla's
    constructor / built by it, logged when the item pages are done), valstacksRestoredPages / valstacksFullPages (recipe ingredients
    taken from the recipe ingredient cache / matched in full); count-only metrics, their ms is not kept. A metric with the optional
    durMs field (the measured work's own duration: setup, titles, recipes, recipesMain, recipeWorker, pieRecipes, recipePages, valstacks,
    foreignPass, foreignPass.<owner>, foreignStates, reindex) also gets a <metric>DurMs column. Metric names the script does not know
    (e.g. one foreignPass.<owner> per foreign page list patch owner) get columns of their own, appended in the order first seen. A run is flagged contaminated=true when the same log run contains BetterUIX's own
    Lucene page-name indexing ("[BetterUIX] handbook search: <n> page names indexed in"), i.e. BetterUIX indexed the handbook itself
    and loaded the machine during the measurement. Logs without timing lines are skipped.

    After writing the CSV the script prints, per (mode, cache) group, the run count and the median / min / max of every metric,
    leaving out contaminated runs.

.PARAMETER LogsDir
    The game's Logs folder (default: %APPDATA%\VintagestoryData\Logs).

.PARAMETER OutFile
    The CSV to write (default: load-timings.csv in the current folder).

.PARAMETER IncludeArchive
    Also scan Logs\Archive\*\client-main.log (default on; -IncludeArchive:$false scans only the current log).

.EXAMPLE
    pwsh tools/Get-LoadTimings.ps1
.EXAMPLE
    pwsh tools/Get-LoadTimings.ps1 -OutFile C:\temp\timings.csv -IncludeArchive:$false
#>
[CmdletBinding()]
param(
    [string]$LogsDir = (Join-Path $env:APPDATA 'VintagestoryData\Logs'),
    [string]$OutFile = 'load-timings.csv',
    [switch]$IncludeArchive = $true
)

$ErrorActionPreference = 'Stop'

$tag = '[EBH-Timing]'
$contaminationPattern = '\[BetterUIX\] handbook search: \d+ page names indexed in'
$timestampPattern = '^(?<ts>\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}:\d{2})'

# Known metrics in milestone order (ms since LevelFinalize); unknown metric names found in the logs are appended.
$knownMetrics = @('setup', 'fingerprints', 'cacheApplied', 'cacheQueued', 'names', 'titles', 'pieRecipes', 'recipePages', 'valstacks', 'recipeWorker',
    'recipes', 'recipesMain', 'itemPages', 'components', 'foreignStates', 'foreignPass', 'reindex', 'build', 'ready', 'incomplete')
# Metrics whose pages= value is a count worth a column of its own (<metric>Pages); count-only metrics keep no ms column.
$countMetrics = @('fingerprints', 'reuse', 'rebuild', 'factory', 'constructed', 'valstacksRestored', 'valstacksFull')
$countOnlyMetrics = @('reuse', 'rebuild', 'factory', 'constructed', 'valstacksRestored', 'valstacksFull')
$frameFields = @('count', 'p50', 'p95', 'p99', 'max', 'over33', 'over50', 'first')

function ConvertTo-Timestamp([string]$text) {
    $parsed = [datetime]::MinValue
    if ([datetime]::TryParseExact($text, 'dd.MM.yyyy HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::None, [ref]$parsed)) {
        return $parsed
    }
    return $null
}

function Read-LogLines([string]$path) {
    # The running game keeps client-main.log open: read with shared access.
    $stream = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    try {
        $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8, $true)
        try {
            while ($null -ne ($line = $reader.ReadLine())) {
                $line
            }
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function ConvertFrom-TimingLine([string]$line) {
    $fields = [ordered]@{}
    $index = $line.IndexOf($tag, [StringComparison]::Ordinal)
    foreach ($token in $line.Substring($index + $tag.Length).Split(' ', [StringSplitOptions]::RemoveEmptyEntries)) {
        $eq = $token.IndexOf('=')
        if ($eq -gt 0) {
            $fields[$token.Substring(0, $eq)] = $token.Substring($eq + 1)
        }
    }
    return $fields
}

function New-Run([string]$session, [int]$number, $start, [string]$logFile) {
    [pscustomobject]@{
        Session      = if ($number -gt 1) { "$session#$number" } else { $session }
        Start        = $start
        LogFile      = $logFile
        Mode         = $null
        EbhVersion   = $null
        Cache        = $null
        Source       = $null
        Pages        = $null
        Contaminated = $false
        Metrics      = [ordered]@{}
        Durations    = [ordered]@{}
        Counts       = [ordered]@{}
        Frames       = [ordered]@{}
        FramesEnd    = $null
        FramesWindow = $null
        HasTiming    = $false
    }
}

function Get-Runs([string]$path, [string]$session) {
    $runs = [Collections.Generic.List[object]]::new()
    $run = $null
    $firstStamp = $null
    $pendingContamination = $false
    foreach ($line in Read-LogLines $path) {
        $stamp = $null
        if ($line -match $timestampPattern) {
            $stamp = ConvertTo-Timestamp $Matches.ts
            if ($null -eq $firstStamp) { $firstStamp = $stamp }
        }
        if ($line -match $contaminationPattern) {
            if ($run) { $run.Contaminated = $true } else { $pendingContamination = $true }
            continue
        }
        if (-not $line.Contains($tag)) {
            continue
        }
        $f = ConvertFrom-TimingLine $line
        if ($f['v'] -ne '1') {
            Write-Warning "${path}: skipping [EBH-Timing] line with unknown format version '$($f['v'])'."
            continue
        }
        $metric = $f['metric']
        if ($metric -eq 'levelFinalize' -or -not $run) {
            $run = New-Run $session ($runs.Count + 1) ($stamp ?? $firstStamp) $path
            if ($pendingContamination) { $run.Contaminated = $true; $pendingContamination = $false }
            $runs.Add($run)
        }
        $run.HasTiming = $true
        $run.Mode = $f['mode']
        $run.EbhVersion = $f['ebh']
        $run.Cache = $f['cache'] # the last line's state wins (pending resolves to warm / cold / resumed later)
        switch ($metric) {
            'levelFinalize' { $run.Source = $f['src'] }
            'frames' {
                foreach ($k in $frameFields) { $run.Frames[$k] = $f[$k] }
                $run.FramesWindow = $f['ms']
                $run.FramesEnd = $f['end']
            }
            default {
                if ($metric -in $countMetrics -and $f['pages'] -and $f['pages'] -ne '-') {
                    $run.Counts[$metric] = $f['pages']
                }
                if ($metric -notin $countOnlyMetrics) {
                    $run.Metrics[$metric] = $f['ms']
                }
                if ($f['durMs'] -and $f['durMs'] -ne '-') {
                    $run.Durations[$metric] = $f['durMs']
                }
                if ($metric -in @('ready', 'build', 'incomplete') -and $f['pages'] -and $f['pages'] -ne '-') {
                    if ($metric -eq 'ready' -or -not $run.Pages) { $run.Pages = $f['pages'] }
                }
            }
        }
    }
    return $runs | Where-Object HasTiming
}

if (-not (Test-Path -LiteralPath $LogsDir -PathType Container)) {
    Write-Host "FAIL: logs folder not found: $LogsDir" -ForegroundColor Red
    exit 1
}

# Every log to scan, labelled by its session (archive folder name or "current").
$logs = [Collections.Generic.List[object]]::new()
$currentLog = Join-Path $LogsDir 'client-main.log'
if (Test-Path -LiteralPath $currentLog) {
    $logs.Add([pscustomobject]@{ Session = 'current'; Path = $currentLog })
}
if ($IncludeArchive) {
    $archive = Join-Path $LogsDir 'Archive'
    if (Test-Path -LiteralPath $archive) {
        foreach ($dir in Get-ChildItem -LiteralPath $archive -Directory | Sort-Object Name) {
            $path = Join-Path $dir.FullName 'client-main.log'
            if (Test-Path -LiteralPath $path) {
                $logs.Add([pscustomobject]@{ Session = $dir.Name; Path = $path })
            }
        }
    }
}

$runs = [Collections.Generic.List[object]]::new()
foreach ($log in $logs) {
    try {
        foreach ($r in @(Get-Runs $log.Path $log.Session)) { $runs.Add($r) }
    }
    catch {
        Write-Warning "$($log.Path): could not be read: $($_.Exception.Message)"
    }
}

if ($runs.Count -eq 0) {
    Write-Host "No [EBH-Timing] lines in $($logs.Count) log(s) under $LogsDir. Set ""LogLoadTimings"": true in ModConfig/evenbetterhandbook.json and load a world." -ForegroundColor Yellow
    exit 0
}

$metricNames = [Collections.Generic.List[string]]::new()
$knownMetrics | ForEach-Object { $metricNames.Add($_) }
$durationNames = [Collections.Generic.List[string]]::new()
foreach ($r in $runs) {
    foreach ($name in $r.Metrics.Keys) {
        if (-not $metricNames.Contains($name)) { $metricNames.Add($name) }
    }
    foreach ($name in $r.Durations.Keys) {
        if (-not $durationNames.Contains($name)) { $durationNames.Add($name) }
    }
}
# Duration columns follow the metric order (known metrics first), then any others.
$durationNames = [Collections.Generic.List[string]]@(@($metricNames | Where-Object { $durationNames.Contains($_) }) +
    @($durationNames | Where-Object { -not $metricNames.Contains($_) }))

$rows = foreach ($r in ($runs | Sort-Object { $_.Start ?? [datetime]::MinValue })) {
    $row = [ordered]@{
        session      = $r.Session
        sessionStart = if ($r.Start) { $r.Start.ToString('yyyy-MM-dd HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture) } else { '' }
        mode         = $r.Mode
        ebhVersion   = $r.EbhVersion
        cache        = $r.Cache
        contaminated = $r.Contaminated.ToString().ToLowerInvariant()
        pages        = $r.Pages
    }
    foreach ($name in $metricNames) { $row[$name] = $r.Metrics[$name] }
    foreach ($name in $durationNames) { $row["${name}DurMs"] = $r.Durations[$name] }
    foreach ($name in $countMetrics) { $row["${name}Pages"] = $r.Counts[$name] }
    $row['framesWindowMs'] = $r.FramesWindow
    foreach ($k in $frameFields) { $row["frames_$k"] = $r.Frames[$k] }
    $row['framesEnd'] = $r.FramesEnd
    $row['levelFinalizeSrc'] = $r.Source
    $row['logFile'] = $r.LogFile
    [pscustomobject]$row
}

$outPath = [IO.Path]::GetFullPath($OutFile, (Get-Location).ProviderPath)
$rows | Export-Csv -LiteralPath $outPath -NoTypeInformation -Encoding utf8
Write-Host "Wrote $(@($rows).Count) run(s) from $($logs.Count) log(s) to $outPath" -ForegroundColor Cyan

# ---------- summary ----------

function Get-Median([double[]]$values) {
    $sorted = $values | Sort-Object
    $n = $sorted.Count
    if ($n % 2 -eq 1) { return $sorted[($n - 1) / 2] }
    return ($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2
}

$summaryColumns = @($metricNames) + @($durationNames | ForEach-Object { "${_}DurMs" }) + @($countMetrics | ForEach-Object { "${_}Pages" }) +
    @('framesWindowMs') + @($frameFields | ForEach-Object { "frames_$_" })
$invariant = [Globalization.CultureInfo]::InvariantCulture
$clean = @($rows | Where-Object { $_.contaminated -ne 'true' })
$excluded = @($rows).Count - $clean.Count
if ($excluded -gt 0) {
    Write-Host "$excluded contaminated run(s) left out of the summary (BetterUIX indexed the handbook itself)." -ForegroundColor Yellow
}

foreach ($group in ($clean | Group-Object mode, cache | Sort-Object Name)) {
    $first = $group.Group[0]
    Write-Host ''
    Write-Host ("mode={0} cache={1}: {2} run(s)" -f $first.mode, $first.cache, $group.Count) -ForegroundColor Green
    $table = foreach ($column in $summaryColumns) {
        $values = [Collections.Generic.List[double]]::new()
        foreach ($row in $group.Group) {
            $text = $row.$column
            $value = 0.0
            if ($text -and [double]::TryParse($text, [Globalization.NumberStyles]::Float, $invariant, [ref]$value)) {
                $values.Add($value)
            }
        }
        if ($values.Count -eq 0) { continue }
        [pscustomobject]@{
            metric = $column
            n      = $values.Count
            median = [math]::Round((Get-Median $values.ToArray()), 1)
            min    = [math]::Round(($values | Measure-Object -Minimum).Minimum, 1)
            max    = [math]::Round(($values | Measure-Object -Maximum).Maximum, 1)
        }
    }
    $table | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
}
