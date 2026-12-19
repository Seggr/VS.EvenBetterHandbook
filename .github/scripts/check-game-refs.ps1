#Requires -Version 7.0
<#
.SYNOPSIS
    Checks the Vintage Story assembly references of a packaged mod dll (the release checks of build.ps1 -Package).
.DESCRIPTION
    Reads the dll's assembly references with System.Reflection.Metadata (the dll is never loaded) and fails (exit 1)
    unless
      1. every Vintage Story assembly it references (VintagestoryAPI, VintagestoryLib, VSEssentials, VSSurvivalMod,
         VSCreativeMod) has exactly the assembly version of that file in -GameDir, and it references VintagestoryAPI;
         with -GameVersion, -GameDir's VintagestoryLib file version must be that game version, and a game before
         1.22.4 (which did not stamp its assemblies) must give 1.0.0.0 references;
      2. the VintagestoryAPI/VintagestoryLib references fit modinfo.json's dependencies.game minimum: 1.0.0.0 fits any
         game; 1.22.<n>.0 fits only a minimum >= 1.22.4 that is not older than 1.22.<n>; prerelease minimums compare on
         major.minor.patch; an unparseable minimum fails.
    Failure lines use build.ps1's format: "PACKAGE FAILED (<label>): dll references VintagestoryAPI <ver> but modinfo
    declares game <min>; <hint>". Under GitHub Actions they are also error annotations. The caller deletes the zip.

    SHARED COPY: this file is duplicated, byte for byte, in BetterUIX and EvenBetterHandbook
    (.github/scripts/check-game-refs.ps1); change both copies together.
.PARAMETER Dll
    The mod dll to check (read from the packaged zip).
.PARAMETER Modinfo
    The modinfo.json packaged with it.
.PARAMETER GameDir
    The game folder the dll was compiled against (VINTAGE_STORY).
.PARAMETER GameVersion
    Optional: the game version GameDir must be (VS_GAME_VERSION in CI), e.g. 1.22.0.
.PARAMETER LibFallback
    Optional: the VS_LIB_FALLBACK folder; referenced third-party libraries taken from there are listed.
.PARAMETER Label
    Shown in failure lines, e.g. "BetterUIX (release package)" or "EvenBetterHandbook (release package)".
.PARAMETER Hint
    Appended to the modinfo-mismatch failure line.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Dll,
    [Parameter(Mandatory)] [string] $Modinfo,
    [Parameter(Mandatory)] [string] $GameDir,
    [string] $GameVersion = '',
    [string] $LibFallback = '',
    [string] $Label = 'release package',
    [string] $Hint = 'build against the game version modinfo.json declares'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$vsAssemblies = [ordered]@{
    VintagestoryAPI = 'VintagestoryAPI.dll'
    VintagestoryLib = 'VintagestoryLib.dll'
    VSEssentials    = 'Mods/VSEssentials.dll'
    VSSurvivalMod   = 'Mods/VSSurvivalMod.dll'
    VSCreativeMod   = 'Mods/VSCreativeMod.dll'
}

function Write-Failure([string] $Message) {
    if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::error::$Message" }
    else { Write-Host $Message -ForegroundColor Red }
}

function Get-References([string] $Path) {
    $stream = [IO.File]::OpenRead($Path)
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        $md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        foreach ($h in $md.AssemblyReferences) {
            $r = $md.GetAssemblyReference($h)
            [pscustomobject]@{ Name = $md.GetString($r.Name); Version = $r.Version }
        }
    }
    finally {
        $pe.Dispose()
        $stream.Dispose()
    }
}

# major.minor.patch of "1.22.0" / "1.23.0-pre.4" / "1.22.0.1234"; $null when it is not one.
function ConvertTo-GameVersion([string] $Text) {
    if ($Text -notmatch '^(\d+)\.(\d+)\.(\d+)(\.\d+)?(-[0-9A-Za-z.]+)?$') { return $null }
    return [version]::new([int]$Matches[1], [int]$Matches[2], [int]$Matches[3])
}

# Same rule as build.ps1's Test-RefFitsMinimum. Returns $null when the minimum is not a version.
function Test-RefFitsMinimum([version] $Ref, [string] $Minimum) {
    if ($Minimum -notmatch '^(\d+)\.(\d+)\.(\d+)(-[0-9A-Za-z.]+)?$') { return $null }
    $min = [version]::new([int]$Matches[1], [int]$Matches[2], [int]$Matches[3])
    if ($Ref -eq [version]'1.0.0.0') { return $true }
    if ($min -lt [version]'1.22.4') { return $false }
    return ([version]::new($Ref.Major, $Ref.Minor, [Math]::Max($Ref.Build, 0)) -le $min)
}

$refs = @(Get-References $Dll)
$problems = [Collections.Generic.List[string]]::new()

# --- 1. The references match the chosen game ---
$gameLib = Join-Path $GameDir 'VintagestoryLib.dll'
if (-not (Test-Path -LiteralPath $gameLib)) { $problems.Add("the game folder $GameDir has no VintagestoryLib.dll") }
$unstamped = $false
if ($GameVersion -and (Test-Path -LiteralPath $gameLib)) {
    # VintagestoryLib's FILE version is the game version (VintagestoryAPI's lags; assembly versions lie).
    $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($gameLib).FileVersion
    $want = ConvertTo-GameVersion $GameVersion
    $have = ConvertTo-GameVersion "$fileVersion"
    if (-not $want) { $problems.Add("game version '$GameVersion' is not a major.minor.patch[-pre] version") }
    elseif ($have -ne $want) { $problems.Add("the game folder's VintagestoryLib file version is $fileVersion, not $GameVersion") }
    # Games before 1.22.4 stamp VintagestoryAPI/Lib as 1.0.0.0.
    $unstamped = $want -and $want -lt [version]'1.22.4'
    Write-Host "Game folder: $GameDir (VintagestoryLib file version $fileVersion; expected $GameVersion)"
}

Write-Host "Vintage Story references of $([IO.Path]::GetFileName($Dll)):"
foreach ($ref in $refs | Where-Object { $vsAssemblies.Contains($_.Name) }) {
    $file = Join-Path $GameDir $vsAssemblies[$ref.Name]
    $expected = if (Test-Path -LiteralPath $file) { [Reflection.AssemblyName]::GetAssemblyName($file).Version } else { $null }
    $ok = $expected -and $ref.Version -eq $expected -and (-not $unstamped -or $ref.Version -eq [version]'1.0.0.0')
    Write-Host ('  {0,-16} {1,-10} game folder: {2}' -f $ref.Name, $ref.Version, $(if ($expected) { $expected } else { 'missing' }))
    if (-not $ok) {
        $problems.Add("$($ref.Name) $($ref.Version) does not match the game folder ($(if ($expected) { $expected } else { 'missing' }))$(if ($unstamped) { ', expected 1.0.0.0' })")
    }
}
if (-not ($refs | Where-Object Name -eq 'VintagestoryAPI')) { $problems.Add('the dll does not reference VintagestoryAPI') }

# Third-party libraries the game folder lacks came from VS_LIB_FALLBACK: show their versions.
if ($LibFallback) {
    foreach ($ref in $refs | Where-Object { -not $vsAssemblies.Contains($_.Name) }) {
        $inGame = Join-Path $GameDir "Lib/$($ref.Name).dll"
        $inFallback = Join-Path $LibFallback "$($ref.Name).dll"
        if (-not (Test-Path -LiteralPath $inGame) -and (Test-Path -LiteralPath $inFallback)) {
            Write-Host ('  fallback lib {0}: referenced {1}, {2} carries {3}' -f $ref.Name, $ref.Version, $inFallback, [Reflection.AssemblyName]::GetAssemblyName($inFallback).Version)
        }
    }
}

if ($problems.Count) {
    foreach ($p in $problems) { Write-Failure "PACKAGE FAILED ($Label): $p" }
    exit 1
}

# --- 2. The references fit modinfo.json's declared minimum game ---
$minGame = try { "$((Get-Content -Raw -LiteralPath $Modinfo | ConvertFrom-Json).dependencies.game)" } catch { '' }
foreach ($name in 'VintagestoryAPI', 'VintagestoryLib') {
    $ref = $refs | Where-Object Name -eq $name | Select-Object -First 1
    if (-not $ref) { continue }
    $fits = Test-RefFitsMinimum $ref.Version $minGame
    if ($fits -ne $true) {
        if ($null -eq $fits) {
            Write-Failure "PACKAGE FAILED ($Label): modinfo declares game '$minGame', which is not a major.minor.patch[-pre] version; zip deleted"
        }
        else {
            Write-Failure "PACKAGE FAILED ($Label): dll references $name $($ref.Version) but modinfo declares game $minGame; $Hint"
        }
        exit 1
    }
}
Write-Host "modinfo game minimum $minGame fits the VS references."
exit 0
