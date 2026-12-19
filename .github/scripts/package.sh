#!/usr/bin/env bash
# Packages a Release build of EvenBetterHandbook as the mod zip and checks it - the tracked equivalent of the
# git-ignored build.ps1 -Package (same zip contents, same checks).
#
# Usage: package.sh <build-output-dir> <dest-dir>
#   <build-output-dir>  the EvenBetterHandbook OutputPath for Release: EvenBetterHandbook/bin/Release/Mods/evenbetterhandbook
#   <dest-dir>          where evenbetterhandbook_<version>.zip is written (CI: Releases); an existing zip is never overwritten
# Run from the repository root (reads EvenBetterHandbook/modinfo.json and EvenBetterHandbook/assets).
#
# The zip root is the mod root and holds an allowlist only (as build.ps1): EvenBetterHandbook.dll, EvenBetterHandbook.pdb,
# modinfo.json, modicon.png (when present), LICENSE, THIRD-PARTY-NOTICES.md (the csproj copies both into the output) and
# assets/ - only asset files that still exist in the source tree (content copies never delete). The
# EvenBetterHandbook.Search sources are compiled into EvenBetterHandbook.dll and its Lucene.NET dependencies are embedded
# in it as resources, so the zip root holds exactly ONE .dll (root-level Lucene dlls would clash with other mods' copies).
#
# Fails (deleting the zip once written) when an expected file is missing, the output modinfo.json differs from the
# repository's, a built binary carries a local absolute path (the Release PathMap did not apply), the zip root does not
# hold exactly one .dll or holds anything outside the allowlist, the dll does not embed exactly the five expected
# dependency resources (check-embedded-deps.ps1), or the dll's Vintage Story references do not match the game in
# VINTAGE_STORY (and VS_GAME_VERSION, when set) or do not fit modinfo.json's dependencies.game (check-game-refs.ps1).
# Both checks need pwsh.
#
# Environment: VINTAGE_STORY (required; the game folder the build used), VS_GAME_VERSION and VS_LIB_FALLBACK
# (optional; set by the CI workflow and the setup-vintagestory action).
# Writes to GITHUB_OUTPUT (when set): version, zip-name, zip-path, artifact-name.
set -euo pipefail

out="${1:?usage: package.sh <build-output-dir> <dest-dir>}"
dest="${2:?usage: package.sh <build-output-dir> <dest-dir>}"
: "${VINTAGE_STORY:?VINTAGE_STORY must name the game folder the build compiled against}"

fail() {
  echo "::error::$*"
  exit 1
}

modinfo=EvenBetterHandbook/modinfo.json
src_assets=EvenBetterHandbook/assets
version="$(jq -er '.version' "$modinfo")"
modid="$(jq -er '.modid' "$modinfo")"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]] \
  || fail "$modinfo version '$version' is not x.y.z or x.y.z-suffix"
[ "$modid" = evenbetterhandbook ] || fail "$modinfo modid '$modid' is not evenbetterhandbook"
zip_name="${modid}_${version}.zip"

dll=EvenBetterHandbook.dll
build_files=("$dll" EvenBetterHandbook.pdb modinfo.json LICENSE THIRD-PARTY-NOTICES.md)
optional_build_files=(modicon.png)

[ -d "$out" ] || fail "Build output folder '$out' does not exist"
[ -d "$out/assets" ] || fail "Missing from the build output: $out/assets/"
for f in "${build_files[@]}"; do
  [ -f "$out/$f" ] || fail "Missing from the build output: $out/$f"
done
cmp -s "$out/modinfo.json" "$modinfo" || fail "$out/modinfo.json differs from $modinfo - stale build output?"

# PathMap check. NUL bytes are dropped first so UTF-16 strings (the user-string heap) are matched
# as well as UTF-8 ones (the PDB path in the debug directory).
needles=(-e '/home/runner' -e 'C:\Users')
if [ -n "${GITHUB_WORKSPACE:-}" ]; then needles+=(-e "$GITHUB_WORKSPACE"); fi
for f in "$dll" EvenBetterHandbook.pdb; do
  hits="$(LC_ALL=C tr -d '\000' < "$out/$f" | LC_ALL=C grep -a -o -i -F "${needles[@]}" | sort -u || true)"
  [ -z "$hits" ] || fail "$f contains local absolute paths (PathMap did not apply): $(printf '%s' "$hits" | tr '\n' ' ')"
done

mkdir -p "$dest"
dest_abs="$(cd "$dest" && pwd)"
zip_path="$dest/$zip_name"
zip_abs="$dest_abs/$zip_name"
# A release zip is never overwritten (build.ps1 -Package refuses too): bump the version instead.
[ ! -e "$zip_abs" ] || fail "$zip_path already exists; release zips are never overwritten - bump the version"

# Stage the allowlist so the zip root is the mod root and assets/ keeps its folder structure.
stage="$(mktemp -d "${RUNNER_TEMP:-/tmp}/evenbetterhandbook-pkg.XXXXXX")"
trap 'rm -rf "$stage"' EXIT
mkdir -p "$stage/mod"
for f in "${build_files[@]}"; do cp "$out/$f" "$stage/mod/"; done
for f in "${optional_build_files[@]}"; do
  if [ -f "$out/$f" ]; then cp "$out/$f" "$stage/mod/"; fi
done
# Only output assets whose source file still exists, so a removed asset is not shipped.
while IFS= read -r rel; do
  if [ -f "$src_assets/$rel" ]; then
    mkdir -p "$stage/mod/assets/$(dirname "$rel")"
    cp "$out/assets/$rel" "$stage/mod/assets/$rel"
  else
    echo "Skipping stale output asset assets/$rel (no longer in $src_assets)"
  fi
done < <(cd "$out/assets" && find . -type f | sed 's:^\./::' | sort)

# -r: recurse into assets/; -X: no extra file attributes; -D: no directory entries.
(cd "$stage/mod" && zip -q -r -X -D "$zip_abs" .)

# From here a failed check deletes the zip this run wrote.
fail_pkg() {
  rm -f "$zip_abs"
  echo "::error::$*"
  echo "Zip deleted: $zip_path"
  exit 1
}

# Exactly one .dll at the zip root, and it is EvenBetterHandbook.dll.
root_dlls="$(unzip -Z1 "$zip_abs" | grep -v '/' | grep -i '\.dll$' || true)"
[ "$root_dlls" = "$dll" ] \
  || fail_pkg "The zip root must hold exactly one .dll ($dll), found: $(printf '%s' "$root_dlls" | tr '\n' ' ')"

# Nothing outside the allowlist at the zip root.
unexpected="$(unzip -Z1 "$zip_abs" | grep -v '^assets/' \
  | grep -v -x -F -e "$dll" -e EvenBetterHandbook.pdb -e modinfo.json -e modicon.png \
      -e LICENSE -e THIRD-PARTY-NOTICES.md || true)"
[ -z "$unexpected" ] || fail_pkg "Unexpected zip contents: $(printf '%s' "$unexpected" | tr '\n' ' ')"

# The checks read the dll and modinfo.json back from the zip.
check="$stage/check"
mkdir -p "$check"
unzip -p "$zip_abs" "$dll" > "$check/$dll"
unzip -p "$zip_abs" modinfo.json > "$check/modinfo.json"
pwsh_run=(pwsh -NoLogo -NoProfile -NonInteractive -File)

# The Lucene.NET dependencies embedded as EvenBetterHandbook.Deps.<file>.dll: exactly the expected five.
"${pwsh_run[@]}" .github/scripts/check-embedded-deps.ps1 -Dll "$check/$dll" \
  || fail_pkg "$dll does not embed exactly the expected dependency resources"

# The game build the packaged dll references (build.ps1 -Package's checks): its Vintage Story references must match
# the game in VINTAGE_STORY (VS_GAME_VERSION when set; 1.22.0 gives 1.0.0.0) and fit modinfo.json's dependencies.game.
if ! "${pwsh_run[@]}" .github/scripts/check-game-refs.ps1 \
    -Dll "$check/$dll" -Modinfo "$check/modinfo.json" -GameDir "$VINTAGE_STORY" \
    -GameVersion "${VS_GAME_VERSION:-}" -LibFallback "${VS_LIB_FALLBACK:-}" \
    -Label 'EvenBetterHandbook (release package)' \
    -Hint 'build against the game modinfo.json declares (VS_GAME_VERSION in .github/workflows/ci.yml)'; then
  rm -f "$zip_abs"
  echo "Zip deleted: $zip_path"
  exit 1
fi

echo "Packaged $zip_path:"
unzip -l "$zip_abs"

if [ -n "${GITHUB_OUTPUT:-}" ]; then
  {
    echo "version=$version"
    echo "zip-name=$zip_name"
    echo "zip-path=$zip_path"
    echo "artifact-name=${modid}_${version}"
  } >> "$GITHUB_OUTPUT"
fi
