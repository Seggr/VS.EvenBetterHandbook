#!/usr/bin/env bash
# Usage: release-notes.sh <tag> <game-version> <owner/repo>
#
# Prints the Markdown release notes for <tag>: what changed since the previous release tag in the
# tag's history (same game line first, see below), from the commit subjects, grouped by their
# Conventional Commit type.
#   feat                      -> New
#   fix                       -> Fixed
#   port, perf, refactor, ... -> Changes (also subjects without a type)
#   docs, ci, build, release, chore, test, style -> left out (nothing a player notices)
# Needs the full history and tags (actions/checkout with fetch-depth: 0).
set -euo pipefail

tag="$1"
game="$2"
repo="$3"

# The previous release is looked for on the same game line first: a version branch (1.23.x) has
# main's tags (v1.2.x) in its history too, and the nearest tag of another line is not "previous".
#   1. nearest tag of the same major.minor (v1.3.3 -> v1.3.2)
#   2. first release of a line: the highest lower version in the history (v1.4.0 -> v1.3.x)
#   3. otherwise the nearest version tag of any line, or none
# The tag's own commit is searched with the tag itself excluded (not "$tag^", which follows only the
# first parent: a tag on a merge would miss everything behind the other parent).
line="$(echo "$tag" | sed -n 's/^\(v[0-9][0-9]*\.[0-9][0-9]*\)\..*$/\1/p')"
prev=""
if [ -n "$line" ]; then
  prev="$(git describe --tags --abbrev=0 --match "$line.*" --exclude "$tag" "$tag" 2>/dev/null || true)"
fi
if [ -z "$prev" ]; then
  prev="$( { git tag -l 'v[0-9]*' --merged "$tag" 2>/dev/null || true; echo "$tag"; } \
    | sort -u -V | awk -v t="$tag" '$0 == t { print last; exit } { last = $0 }' || true)"
fi
if [ -z "$prev" ]; then
  prev="$(git describe --tags --abbrev=0 --match 'v[0-9]*' --exclude "$tag" "$tag" 2>/dev/null || true)"
fi
if [ -n "$prev" ]; then
  range="$prev..$tag"
else
  range="$tag"
fi

new=()
fixed=()
changes=()
while IFS= read -r subject; do
  [ -n "$subject" ] || continue
  type=""
  text="$subject"
  if [[ "$subject" =~ ^([a-zA-Z]+)(\([^\)]*\))?!?:[[:space:]]*(.*)$ ]]; then
    type="${BASH_REMATCH[1],,}"
    text="${BASH_REMATCH[3]}"
  fi
  text="${text^}"
  case "$type" in
    feat) new+=("$text") ;;
    fix) fixed+=("$text") ;;
    docs|ci|build|release|chore|test|tests|style) ;;
    *) changes+=("$text") ;;
  esac
done < <(git log --no-merges --reverse --format=%s "$range")

game_line="$(echo "$game" | cut -d. -f1,2)"
echo "For Vintage Story $game_line ($game or later)."

section() {
  local title="$1"
  shift
  [ "$#" -gt 0 ] || return 0
  echo
  echo "### $title"
  echo
  local item
  for item in "$@"; do
    echo "- $item"
  done
}

section "New" "${new[@]+"${new[@]}"}"
section "Fixed" "${fixed[@]+"${fixed[@]}"}"
section "Changes" "${changes[@]+"${changes[@]}"}"

if [ "${#new[@]}" -eq 0 ] && [ "${#fixed[@]}" -eq 0 ] && [ "${#changes[@]}" -eq 0 ]; then
  echo
  echo "Maintenance release: no player-facing changes."
fi

if [ -n "$prev" ]; then
  echo
  echo "Full list of commits: https://github.com/$repo/compare/$prev...$tag"
fi
