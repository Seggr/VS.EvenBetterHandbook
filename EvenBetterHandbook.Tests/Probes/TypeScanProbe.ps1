#requires -Version 7
<#
.SYNOPSIS
    Reproduces Vintage Story's mod type scan (ModContainer.GetModSystems -> Assembly.GetTypes()) on EvenBetterHandbook.dll in
    isolation: the dll is copied ALONE into a fresh temp folder, loaded with Assembly.LoadFrom, and only the game's own dlls
    (game dir, Lib/, Mods/) are resolvable - no Lucene.NET / J2N / Microsoft.Extensions.* files anywhere. No EBH type is touched
    before GetTypes(), so the module initializer (embedded-dependency resolver) has NOT run - exactly like VS.

    Run it in a fresh pwsh process (pwsh 7.6+ runs on .NET 10, the game's runtime). Exit 0 = scan clean and the ModSystem found.

    Regression guard for the 0.1.0 deploy failure (HandbookIndex+KeyCollector implemented Lucene's ICollector, so GetTypes()
    threw before the resolver existed). Run by TypeScanTests (copied to the test output under Probes/); also usable by hand.

.PARAMETER ModDll
    Path to the built EvenBetterHandbook.dll.
.PARAMETER GameDir
    Vintage Story 1.22 install (default: VINTAGE_STORY env var, else A:\Vintagestory-1.22.7).
.PARAMETER WorkDir
    Optional empty folder for the isolated copy (the caller deletes it after this process exits - the loaded dll stays locked
    until then). Default: a new folder under the temp path.
#>
param(
    [Parameter(Mandatory)][string]$ModDll,
    [string]$GameDir = $(if ($env:VINTAGE_STORY) { $env:VINTAGE_STORY } else { 'A:\Vintagestory-1.22.7' }),
    [string]$WorkDir
)
$ErrorActionPreference = 'Stop'

$iso = if ($WorkDir) { $WorkDir } else { Join-Path ([IO.Path]::GetTempPath()) ("ebh-typescan-" + [Guid]::NewGuid().ToString('N')) }
New-Item -ItemType Directory -Path $iso -Force | Out-Null
$dll = Join-Path $iso 'EvenBetterHandbook.dll'
Copy-Item -LiteralPath $ModDll -Destination $dll

# Resolver: game dlls only (what VS itself can resolve before our module initializer has run).
$gameDirs = @($GameDir, (Join-Path $GameDir 'Lib'), (Join-Path $GameDir 'Mods'))
$code = @'
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
public static class EbhGameOnlyResolver
{
    public static string[] Dirs;
    public static System.Collections.Generic.List<string> Misses = new System.Collections.Generic.List<string>();
    public static void Install(string[] dirs)
    {
        Dirs = dirs;
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            foreach (string d in Dirs)
            {
                string p = Path.Combine(d, name.Name + ".dll");
                if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p);
            }
            lock (Misses) Misses.Add(name.FullName);
            return null;
        };
    }
}
'@
Add-Type -TypeDefinition $code
[EbhGameOnlyResolver]::Install($gameDirs)

$asm = [Reflection.Assembly]::LoadFrom($dll)
$failed = $false
try {
    $types = $asm.GetTypes()
}
catch [Reflection.ReflectionTypeLoadException] {
    $failed = $true
    $ex = $_.Exception
    $types = $ex.Types
    Write-Host "GetTypes() threw ReflectionTypeLoadException" -ForegroundColor Red
    Write-Host ("  null types: {0} of {1}" -f @($types | Where-Object { $null -eq $_ }).Count, $types.Count)
    $ex.LoaderExceptions | ForEach-Object {
        $tn = if ($_ -is [TypeLoadException]) { $_.TypeName } else { '' }
        "  LOADER: [{0}] {1} {2}" -f $_.GetType().Name, $tn, $_.Message
    } | Sort-Object -Unique | ForEach-Object { Write-Host $_ }
}

# Which types failed: retry each type token individually (GetTypes() only gives nulls, not names).
if ($failed) {
    Write-Host "Failing types (by metadata token):" -ForegroundColor Yellow
    $mod = $asm.ManifestModule
    $stream = [IO.File]::OpenRead($dll)
    $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
    $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    foreach ($h in $md.TypeDefinitions) {
        $td = $md.GetTypeDefinition($h)
        $name = $md.GetString($td.Name)
        $ns = $md.GetString($td.Namespace)
        $decl = $td.GetDeclaringType()
        while (-not $decl.IsNil) {
            $dt = $md.GetTypeDefinition($decl)
            $name = $md.GetString($dt.Name) + '+' + $name
            $ns = $md.GetString($dt.Namespace)
            $decl = $dt.GetDeclaringType()
        }
        $full = if ($ns) { "$ns.$name" } else { $name }
        if ($full -eq '<Module>') { continue }
        $token = [Reflection.Metadata.Ecma335.MetadataTokens]::GetToken([Reflection.Metadata.EntityHandle]$h)
        try { $null = $mod.ResolveType($token) }
        catch {
            $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }
            Write-Host ("  {0}: {1}" -f $full, $e.Message)
        }
    }
    $pe.Dispose(); $stream.Dispose()
}

$ok = $types | Where-Object { $null -ne $_ }
$modSystem = $ok | Where-Object { $_.FullName -eq 'EvenBetterHandbook.EvenBetterHandbookModSystem' }
$isModSystem = $false
if ($modSystem) { $isModSystem = $modSystem.BaseType.FullName -eq 'Vintagestory.API.Common.ModSystem' }

Write-Host ("Types loaded: {0}; EvenBetterHandbookModSystem found: {1} (ModSystem subclass: {2})" -f $ok.Count, [bool]$modSystem, $isModSystem)

# Next VS steps (both sides): instantiate the ModSystem (runs the module initializer first), ShouldLoad, ExecuteOrder.
$shouldLoadOk = $false
if ($isModSystem) {
    try {
        $inst = [Activator]::CreateInstance($modSystem)
        $sideType = $modSystem.BaseType.Assembly.GetType('Vintagestory.API.Common.EnumAppSide')
        $server = $inst.ShouldLoad([Enum]::Parse($sideType, 'Server'))
        $client = $inst.ShouldLoad([Enum]::Parse($sideType, 'Client'))
        $order = $inst.ExecuteOrder()
        Write-Host ("ModSystem: ShouldLoad(Server)={0} ShouldLoad(Client)={1} ExecuteOrder={2}" -f $server, $client, $order)
        $shouldLoadOk = (-not $server) -and $client
    }
    catch {
        Write-Host ("ModSystem instantiation/ShouldLoad failed: {0}" -f $_.Exception) -ForegroundColor Red
    }
}
if (-not $shouldLoadOk) { $failed = $true }
$lucene = [AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -match '^(Lucene|J2N|Microsoft\.Extensions)' }
Write-Host ("Embedded deps loaded during scan: {0}" -f (@($lucene | ForEach-Object { $_.GetName().Name }) -join ', '))
Write-Host ("Unresolved assembly requests: {0}" -f (([EbhGameOnlyResolver]::Misses | Sort-Object -Unique) -join '; '))

Remove-Item -LiteralPath $iso -Recurse -Force -ErrorAction SilentlyContinue
if ($failed -or -not $isModSystem) { Write-Host 'PROBE FAIL' -ForegroundColor Red; exit 1 }
Write-Host 'PROBE PASS' -ForegroundColor Green
exit 0
