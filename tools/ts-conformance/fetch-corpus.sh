#!/usr/bin/env bash
# Fetches the TypeScript sources of the packages in corpus.tsv at their pinned commits, with each package's licence.
# Destination: $ONEECMA_TS_CORPUS if set, else ${ONEECMA_HOME:-$HOME/oneecma}/ts-corpus. Needs git.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
dest="${ONEECMA_TS_CORPUS:-${ONEECMA_HOME:-$HOME/oneecma}/ts-corpus}"
stamp="$dest/.fetched-ok"
if [ -f "$stamp" ] && cmp -s "$stamp" "$here/corpus.tsv"; then echo "corpus already at $dest"; exit 0; fi
rm -rf "$dest"; mkdir -p "$dest"
work="$(mktemp -d "${TMPDIR:-/tmp}/ts-corpus.XXXXXX")"
trap 'rm -rf "$work"' EXIT
while IFS=$'\t' read -r name repo sha licence dirs; do
  case "$name" in ''|'#'*) continue ;; esac
  git init -q "$work/$name"
  git -C "$work/$name" remote add origin "https://github.com/$repo"
  # Cone mode: the named directories plus the files at the root, where the licence is.
  # shellcheck disable=SC2086
  git -C "$work/$name" sparse-checkout set $dirs
  git -C "$work/$name" fetch -q --depth 1 --filter=blob:none origin "$sha"
  git -C "$work/$name" -c advice.detachedHead=false checkout -q FETCH_HEAD
  mkdir -p "$dest/$name"
  for dir in $dirs; do
    mkdir -p "$dest/$name/$(dirname "$dir")"
    cp -r "$work/$name/$dir" "$dest/$name/$dir"
  done
  # A monorepo may keep the licence with the package rather than at the root.
  for dir in . $dirs; do
    find "$work/$name/$dir" "$work/$name/$(dirname "$dir")" -maxdepth 1 -iname 'license*' -exec cp {} "$dest/$name/" \;
  done
  compgen -G "$dest/$name/[Ll][Ii][Cc]*" >/dev/null || { echo "$name: no licence file found" >&2; exit 1; }
  echo "$name $sha ($licence)"
done < "$here/corpus.tsv"
cp "$here/corpus.tsv" "$stamp"
