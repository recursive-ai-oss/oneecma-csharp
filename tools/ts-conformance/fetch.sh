#!/usr/bin/env bash
# Fetches the TypeScript conformance tests and their baselines at the commit in pin.txt, by sparse checkout.
# Only test data and the licence are materialized; the compiler's source and libraries never are.
# Destination: $ONEECMA_TYPESCRIPT if set, else ${ONEECMA_HOME:-$HOME/oneecma}/typescript/<sha>. Needs git.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
sha="$(head -n1 "$here/pin.txt" | tr -d '[:space:]')"
dest="${ONEECMA_TYPESCRIPT:-${ONEECMA_HOME:-$HOME/oneecma}/typescript/$sha}"
if [ -f "$dest/.fetched-ok" ]; then echo "TypeScript tests $sha already at $dest"; exit 0; fi
rm -rf "$dest"; mkdir -p "$dest"
git -C "$dest" init -q
git -C "$dest" remote add origin https://github.com/microsoft/TypeScript
# The patterns are in place before anything is checked out. Baselines: the flat files only, without the type and symbol dumps.
git -C "$dest" sparse-checkout set --no-cone \
  '/LICENSE.txt' '/tests/cases/conformance/' \
  '/tests/baselines/reference/*' '!/tests/baselines/reference/*/' \
  '!/tests/baselines/reference/*.types' '!/tests/baselines/reference/*.symbols'
git -C "$dest" fetch -q --depth 1 --filter=blob:none origin "$sha"
git -C "$dest" -c advice.detachedHead=false checkout -q FETCH_HEAD
if [ -e "$dest/src" ] || [ -e "$dest/lib" ]; then echo "unexpected: compiler source was materialized" >&2; rm -rf "$dest"; exit 1; fi
[ -d "$dest/tests/cases/conformance" ] || { echo "unexpected layout" >&2; exit 1; }
touch "$dest/.fetched-ok"
echo "TypeScript tests $sha fetched to $dest"
