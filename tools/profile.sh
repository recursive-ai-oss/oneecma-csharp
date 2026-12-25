#!/usr/bin/env bash
# Says why a script is slow: tools/profile.sh <script.js | react-ssr | react-client | vue | preact-dom> [runs] [options]
# See tools/OneEcma.Profile/README.md. Builds the engine with its counters into artifacts/profile, apart from the normal build.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="${ONEECMA_PROFILE_ARTIFACTS:-${ONEECMA_ARTIFACTS:-$here/../artifacts}/profile}"
log="$(mktemp)"
trap 'rm -f "$log"' EXIT
if ! dotnet build "$here/OneEcma.Profile/OneEcma.Profile.csproj" -c Release -p:OneEcmaProfile=true "-p:ArtifactsPath=$out/" -v quiet -clp:NoSummary >"$log" 2>&1; then
  cat "$log" >&2
  exit 1
fi
exec dotnet "$out/bin/OneEcma.Profile/release/oneecma-profile.dll" "$@"
