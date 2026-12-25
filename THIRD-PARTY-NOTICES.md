# Third-party notices

## Scope

This file lists the third-party material that EvenBetterHandbook ships, the components it builds against or works
with, and the material used only for development. EvenBetterHandbook's own work is released under the Zero-Clause BSD
licence (SPDX `0BSD`, see [`LICENSE`](LICENSE)). That licence covers **EvenBetterHandbook's own work only** and grants
**no rights** in anything listed below: those components belong to their own owners and come with their own licences
and terms, which anyone using, modifying or redistributing EvenBetterHandbook must also follow.

## What EvenBetterHandbook redistributes

A release zip (`Releases/evenbetterhandbook_<version>.zip`) holds an allowlist only: `EvenBetterHandbook.dll`,
`EvenBetterHandbook.pdb`, `modinfo.json`, `modicon.png` (when present), `LICENSE`, this file and the `assets/` folder.
Everything in it is EvenBetterHandbook's own work except the embedded libraries below.

| Component | Files | Owner | Licence |
|---|---|---|---|
| **Lucene.Net** (4.8.0-beta00018) | Embedded in `EvenBetterHandbook.dll` as the resource `EvenBetterHandbook.Deps.Lucene.Net.dll` | The Apache Software Foundation (<https://lucenenet.apache.org/>) | Apache License 2.0. Full text, including the licences of code Lucene.Net incorporates (Unicode, Python, Brics automaton, Snowball, ...), in `assets/evenbetterhandbook/licenses/Lucene.Net-LICENSE.txt`; NOTICE in `assets/evenbetterhandbook/licenses/Lucene.Net-NOTICE.txt` and below. |
| **Lucene.Net.Analysis.Common** (4.8.0-beta00018) | Embedded in `EvenBetterHandbook.dll` as the resource `EvenBetterHandbook.Deps.Lucene.Net.Analysis.Common.dll` | The Apache Software Foundation (<https://lucenenet.apache.org/>) | Apache License 2.0. The package ships the same LICENSE and NOTICE as Lucene.Net (same files as above). |
| **J2N** (2.1.0) | Embedded in `EvenBetterHandbook.dll` as the resource `EvenBetterHandbook.Deps.J2N.dll` | Copyright 2019-2024 J2N (author NightOwl888, <https://github.com/NightOwl888/J2N>) | Apache License 2.0. Full text in `assets/evenbetterhandbook/licenses/J2N-LICENSE.txt`. The package has no NOTICE file. |
| **Microsoft.Extensions.Configuration.Abstractions** (8.0.0) | Embedded in `EvenBetterHandbook.dll` as the resource `EvenBetterHandbook.Deps.Microsoft.Extensions.Configuration.Abstractions.dll` | .NET Foundation and Contributors / Microsoft Corporation (<https://github.com/dotnet/runtime>) | MIT License. Full text in `assets/evenbetterhandbook/licenses/Microsoft.Extensions-LICENSE.txt`. |
| **Microsoft.Extensions.Primitives** (8.0.0) | Embedded in `EvenBetterHandbook.dll` as the resource `EvenBetterHandbook.Deps.Microsoft.Extensions.Primitives.dll` | .NET Foundation and Contributors / Microsoft Corporation (<https://github.com/dotnet/runtime>) | MIT License. Full text in `assets/evenbetterhandbook/licenses/Microsoft.Extensions-LICENSE.txt` (the same text as above). |

The five libraries are the unmodified release assemblies of their NuGet packages. They are embedded as resources in
`EvenBetterHandbook.dll` (the mod ships as one dll) and loaded from there at run time; they power the handbook search.
Their licence texts are copied unmodified from the packages into `assets/evenbetterhandbook/licenses/`. The NOTICE of
Lucene.Net and Lucene.Net.Analysis.Common, as required by section 4(d) of the Apache License 2.0, reads:

```text
Apache Lucene.Net
Copyright 2006-2026 The Apache Software Foundation

This product includes software developed at
The Apache Software Foundation (http://www.apache.org/).
```

## Components EvenBetterHandbook builds against but does not redistribute

Every assembly reference in `EvenBetterHandbook/EvenBetterHandbook.csproj` is marked `<Private>false</Private>`, so
none of them is copied into the build output or the release zip. They are loaded at run time from the player's own
Vintage Story install. The versions below are those of the Vintage Story 1.22.7 install the mod is built against.
Licences can change; the linked source is authoritative, not this summary.

| Component | Owner | Licence / terms | Source |
|---|---|---|---|
| **Vintage Story** - the game, its program files and all of its assets (art, sounds, models, text, translations) | Anego Studios SIA | Proprietary. Use is governed by Anego Studios' own terms. | <https://www.vintagestory.at/tos.html> |
| **VintagestoryAPI** (`VintagestoryAPI.dll`) | Anego Studios | Proprietary, "All rights reserved". The published source may be used as a basis for Vintage Story mods; it may not be sold, or copied, compiled or distributed in unmodified form. | <https://github.com/anegostudios/vsapi/blob/master/license.txt> |
| **VintagestoryLib** (`VintagestoryLib.dll`) | Anego Studios | Proprietary, part of the game; falls under the game's terms above. | <https://www.vintagestory.at/tos.html> |
| **Official content mods** (`VSEssentials.dll`, `VSSurvivalMod.dll`) | Anego Studios | Proprietary, "All rights reserved" - the same terms as VintagestoryAPI. | <https://github.com/anegostudios/vsessentialsmod/blob/master/license.txt><br><https://github.com/anegostudios/vssurvivalmod/blob/master/license.txt> |
| **Harmony** (Lib.Harmony, `0Harmony.dll`, 2.4.2, shipped with Vintage Story) | Andreas Pardeike | MIT License | <https://github.com/pardeike/Harmony/blob/master/LICENSE> |
| **Newtonsoft.Json** (`Newtonsoft.Json.dll`, 13.0.4, shipped with Vintage Story) | James Newton-King | MIT License | <https://github.com/JamesNK/Newtonsoft.Json/blob/master/LICENSE.md> |
| **cairo-sharp** (`cairo-sharp.dll`, shipped with Vintage Story) | Not stated in the binary | **Not verified.** The copy shipped with the game carries no product, company or copyright information. See the terms that come with Vintage Story, which ships it. | `Lib\cairo-sharp.dll` in the Vintage Story install |
| **.NET runtime and base class libraries** (`net10.0`) | .NET Foundation and contributors | MIT License | <https://github.com/dotnet/runtime/blob/main/LICENSE.TXT> |

## Development-only material (not shipped)

The test project (`EvenBetterHandbook.Tests`) uses the packages below. They are restored from NuGet for development
and are never part of the release zip. Licences as declared in each package's `.nuspec`. The test project also loads
game assemblies (VintagestoryAPI, cairo-sharp, OpenTK, Newtonsoft.Json, protobuf-net, SkiaSharp) from the local
Vintage Story install; they are copied into the local test output only and never committed or shipped.

| Package | Version | Owner | Licence |
|---|---|---|---|
| **xunit** | 2.9.2 | .NET Foundation (authors: jnewkirk, bradwilson) | Apache-2.0 |
| **xunit.runner.visualstudio** | 2.8.2 | .NET Foundation (authors: jnewkirk, bradwilson) | Apache-2.0 |
| **Microsoft.NET.Test.Sdk** | 17.11.1 | Microsoft Corporation | MIT |

Other notes:

- Where code comments name or quote parts of Vintage Story's code, that code remains Anego Studios' property.
- The search library was first written as part of BetterUIX (same author, 0BSD) and moved here.
