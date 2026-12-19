#!/usr/bin/env bash
# Puts the Vintage Story assemblies the mod compiles against into VS_DIR, and the third-party libraries the game
# archive lacks into VS_FALLBACK_DIR.
# SHARED COPY: this file is duplicated, byte for byte, in BetterUIX and EvenBetterHandbook
# (.github/actions/setup-vintagestory/fetch.sh); change both copies together.
#
# Inputs (environment):
#   VS_VERSION       game version, e.g. 1.22.0
#   VS_URL           the dedicated-server archive (vs_server_linux-x64_<ver>.tar.gz) named by the official version index
#   VS_MD5           that archive's md5 from the official version index; the download must match it
#   VS_DIR           target folder for the game files, laid out like a game install (VintagestoryAPI.dll, Lib/, Mods/)
#   VS_FALLBACK_DIR  target folder for third-party libraries missing from VS_DIR/Lib (exported as VS_LIB_FALLBACK)
#   VS_NUGET         optional; NuGet flat-container base URL, default https://api.nuget.org/v3-flatcontainer
#                    (overridable, like VS_URL, only to exercise this script against local files)
#
# If both folders already hold every required DLL (restored from the cache, whose key carries VS_VERSION and VS_MD5)
# nothing is downloaded. Otherwise the dedicated-server archive (~51 MB) is downloaded, its md5 checked against the
# index, and only VintagestoryAPI.dll, VintagestoryLib.dll, Lib/*.dll and Mods/*.dll (the official content mods) are
# extracted; the archive itself is deleted. Game files never leave the runner except through the actions/cache entry.
#
# The server archive has no Lib/OpenTK.Graphics.dll or Lib/OpenTK.Core.dll (client-only libraries), which BetterUIX
# references (EvenBetterHandbook's mod project does not; only its local tests do). Rather than downloading the ~590 MB client archive, those THIRD-PARTY libraries come from their NuGet
# packages (pinned version and SHA-512; the version the game's VintagestoryLib references) into VS_FALLBACK_DIR, which
# Directory.Build.props' VS_LIB_FALLBACK uses for Lib references missing from VINTAGE_STORY. Vintage Story assemblies
# (VintagestoryAPI, VintagestoryLib, Mods/*) never come from anywhere but the md5-checked official archive.
#
# Writes to GITHUB_OUTPUT (when set): archive=<server|cached>, downloaded=<true|false>, fallback=<space-separated dlls>.
set -euo pipefail

: "${VS_VERSION:?}" "${VS_URL:?}" "${VS_MD5:?}" "${VS_DIR:?}" "${VS_FALLBACK_DIR:?}"
nuget="${VS_NUGET:-https://api.nuget.org/v3-flatcontainer}"

# Files that must come from the official archive.
required=(
  VintagestoryAPI.dll
  VintagestoryLib.dll
  Lib/0Harmony.dll
  Lib/Newtonsoft.Json.dll
  Lib/cairo-sharp.dll
  Lib/SkiaSharp.dll
  Mods/VSEssentials.dll
  Mods/VSSurvivalMod.dll
)

# Third-party Lib DLLs the build needs; one the archive's Lib/ lacks is taken from NuGet.
# <dll>|<package id>|<version>|<path in the package>|<sha512 of the .nupkg>
# OpenTK 4.9.4: Vintage Story 1.22.x's VintagestoryLib references OpenTK.Graphics 4.9.4.0, and these package DLLs are
# byte-identical to the ones in a 1.22.7 install's Lib/.
third_party=(
  "OpenTK.Graphics.dll|opentk.graphics|4.9.4|lib/netcoreapp3.1/OpenTK.Graphics.dll|213ea2908936cba87c57c40969b9007866a81cf8975ba01f54d39c90a6bf273c15560145764c46f10e420853e311dbdcb6729c2c697cb3cad5b3dcb3cab434e4"
  "OpenTK.Core.dll|opentk.core|4.9.4|lib/netstandard2.1/OpenTK.Core.dll|3e5d41111933e543180b794f42e43e15d5a9767acad447310d0702dffa24df57baaa44792004cb847fc0a3c56b8441415326d97477cb20b069bc21e4a7e59fc7"
)

# Prints the required files missing from VS_DIR and the third-party DLLs missing from both folders, one per line.
missing_dlls() {
  local f entry
  for f in "${required[@]}"; do
    test -f "$VS_DIR/$f" || printf '%s\n' "$f"
  done
  for entry in "${third_party[@]}"; do
    f="${entry%%|*}"
    test -f "$VS_DIR/Lib/$f" || test -f "$VS_FALLBACK_DIR/$f" || printf 'Lib/%s\n' "$f"
  done
}

# The third-party DLLs present in VS_FALLBACK_DIR, space-separated.
fallback_list() {
  local entry f out=""
  for entry in "${third_party[@]}"; do
    f="${entry%%|*}"
    if [ -f "$VS_FALLBACK_DIR/$f" ]; then out="$out $f"; fi
  done
  printf '%s' "${out# }"
}

set_output() {
  if [ -n "${GITHUB_OUTPUT:-}" ]; then
    printf '%s=%s\n' "$1" "$2" >> "$GITHUB_OUTPUT"
  fi
}

fail() {
  echo "::error::$*"
  exit 1
}

if [ -z "$(missing_dlls)" ] && [ "$(cat "$VS_DIR/.archive-md5" 2>/dev/null || true)" = "$VS_MD5" ]; then
  echo "Using cached Vintage Story ${VS_VERSION} assemblies (server archive md5 ${VS_MD5}) in $VS_DIR"
  fb="$(fallback_list)"
  if [ -n "$fb" ]; then echo "Third-party fallback libraries in $VS_FALLBACK_DIR: $fb"; fi
  set_output archive cached
  set_output downloaded false
  set_output fallback "$fb"
  exit 0
fi

work="$(mktemp -d "${RUNNER_TEMP:-/tmp}/vs-server.XXXXXX")"
trap 'rm -rf "$work"' EXIT
archive="$work/archive.tar.gz"

echo "Downloading the server archive: $VS_URL"
curl -fL --retry 3 --retry-delay 5 --connect-timeout 30 -sS -o "$archive" "$VS_URL" \
  || fail "Could not download $VS_URL"
echo "Downloaded $(du -h "$archive" | cut -f1)"
actual_md5="$(md5sum "$archive" | cut -d' ' -f1)"
[ "$actual_md5" = "$VS_MD5" ] \
  || fail "md5 mismatch for $VS_URL: got $actual_md5, the version index says $VS_MD5"
echo "md5 $actual_md5 matches the version index"

tar -tzf "$archive" > "$work/entries"

# The archive may or may not wrap everything in a top-level folder (or "./"). Find the shallowest
# VintagestoryAPI.dll and treat whatever precedes it as the prefix to strip.
api="$(grep -E '(^|/)VintagestoryAPI\.dll$' "$work/entries" \
  | awk -F/ '{ print NF "\t" $0 }' | sort -n | head -n 1 | cut -f2- || true)"
[ -n "$api" ] || fail "The server archive has no VintagestoryAPI.dll"
prefix="${api%VintagestoryAPI.dll}"
strip="$(printf '%s' "$prefix" | tr -cd '/' | wc -c)"
echo "Archive prefix: '${prefix}' (stripping ${strip} path component(s))"

# Exact member names to extract: the two game assemblies and the DLLs directly under Lib/ and Mods/.
awk -v p="$prefix" '
  substr($0, 1, length(p)) == p {
    r = substr($0, length(p) + 1)
    if (r == "VintagestoryAPI.dll" || r == "VintagestoryLib.dll" || r ~ /^Lib\/[^\/]+\.dll$/ || r ~ /^Mods\/[^\/]+\.dll$/) print
  }' "$work/entries" > "$work/members"

rm -rf "$VS_DIR" "$VS_FALLBACK_DIR"
mkdir -p "$VS_DIR" "$VS_FALLBACK_DIR"
tar -xzf "$archive" -C "$VS_DIR" --strip-components="$strip" \
  --no-wildcards --verbatim-files-from -T "$work/members"
rm -f "$archive"

# Third-party libraries the archive lacks: from their pinned NuGet packages.
for entry in "${third_party[@]}"; do
  IFS='|' read -r dll id ver member sha <<< "$entry"
  if [ -f "$VS_DIR/Lib/$dll" ]; then continue; fi
  pkg="$work/$id.$ver.nupkg"
  url="$nuget/$id/$ver/$id.$ver.nupkg"
  echo "Lib/$dll is not in the server archive; taking it from NuGet $id $ver"
  curl -fL --retry 3 --retry-delay 5 --connect-timeout 30 -sS -o "$pkg" "$url" \
    || fail "Could not download $url"
  actual_sha="$(sha512sum "$pkg" | cut -d' ' -f1)"
  [ "$actual_sha" = "$sha" ] || fail "SHA-512 mismatch for $url: got $actual_sha, pinned $sha"
  { unzip -p "$pkg" "$member" > "$VS_FALLBACK_DIR/$dll" && [ -s "$VS_FALLBACK_DIR/$dll" ]; } \
    || fail "$url has no $member"
done

missing="$(missing_dlls)"
[ -z "$missing" ] || fail "Still missing after the download: $(printf '%s' "$missing" | tr '\n' ' ')"
echo "$VS_MD5" > "$VS_DIR/.archive-md5"

fb="$(fallback_list)"
echo "::notice::Vintage Story ${VS_VERSION} assemblies taken from the server archive (md5 ${VS_MD5})${fb:+; third-party fallback from NuGet: $fb}"
for f in "${required[@]}"; do
  echo "  $f  $(du -h "$VS_DIR/$f" | cut -f1)"
done
for f in $fb; do
  echo "  (fallback) Lib/$f  $(du -h "$VS_FALLBACK_DIR/$f" | cut -f1)"
done
set_output archive server
set_output downloaded true
set_output fallback "$fb"
