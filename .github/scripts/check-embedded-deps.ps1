#Requires -Version 7.0
<#
.SYNOPSIS
    Checks that EvenBetterHandbook.dll embeds exactly the expected Lucene.NET dependency resources (build.ps1 -Package's check).
.DESCRIPTION
    The handbook search's Lucene.NET runtime dlls ship INSIDE EvenBetterHandbook.dll as manifest resources
    EvenBetterHandbook.Deps.<file>.dll (EvenBetterHandbook.csproj target EvenBetterHandbookEmbedDependencies; loaded at run
    time by EmbeddedAssemblies). Reads the dll with System.Reflection.Metadata (never loads it) and fails (exit 1) unless it
    embeds exactly J2N, Lucene.Net, Lucene.Net.Analysis.Common, Microsoft.Extensions.Configuration.Abstractions and
    Microsoft.Extensions.Primitives, each at least 4096 bytes, and no other EvenBetterHandbook.Deps.* resource.
    EvenBetterHandbook-only (BetterUIX embeds nothing); the caller deletes the zip on failure.
.PARAMETER Dll
    The EvenBetterHandbook.dll to check (read from the packaged zip).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Dll
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$prefix = 'EvenBetterHandbook.Deps.'
$expected = @('J2N', 'Lucene.Net', 'Lucene.Net.Analysis.Common', 'Microsoft.Extensions.Configuration.Abstractions',
    'Microsoft.Extensions.Primitives') | ForEach-Object { "$prefix$_.dll" }

$embedded = @{}
$stream = [IO.File]::OpenRead($Dll)
$pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
try {
    $md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    $resources = $pe.GetSectionData($pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
    foreach ($handle in $md.ManifestResources) {
        $res = $md.GetManifestResource($handle)
        $name = $md.GetString($res.Name)
        if ($name -like "$prefix*") {
            # Each embedded resource starts with its 4-byte little-endian length.
            $embedded[$name] = [BitConverter]::ToInt32([byte[]]@($resources.GetContent([int]$res.Offset, 4)), 0)
        }
    }
}
finally {
    $pe.Dispose()
    $stream.Dispose()
}

$missing = @($expected | Where-Object { -not $embedded.ContainsKey($_) -or $embedded[$_] -lt 4096 })
$extra = @($embedded.Keys | Where-Object { $expected -notcontains $_ })
Write-Host "Embedded dependencies of $([IO.Path]::GetFileName($Dll)):"
foreach ($name in $expected) {
    Write-Host ('  {0,-70} {1}' -f $name, $(if ($embedded.ContainsKey($name)) { '{0:N0} bytes' -f $embedded[$name] } else { 'MISSING' }))
}
if ($missing.Count -gt 0 -or $extra.Count -gt 0) {
    $message = "embedded dependencies wrong. Missing/empty: {0}. Unexpected: {1}" -f ($missing -join ', '), ($extra -join ', ')
    if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::error::$message" } else { Write-Host "FAIL: $message" -ForegroundColor Red }
    exit 1
}
exit 0
