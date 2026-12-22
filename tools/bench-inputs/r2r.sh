#!/usr/bin/env bash
# Cold start with and without ReadyToRun, on linux-x64. Run shootout.sh first: it builds the runner normally and writes the
# workload scripts. This publishes a second copy of the runner with every application assembly, the engine included, compiled
# ahead of time, then starts fresh processes of the two builds in turn and prints the median of load plus first run.
# usage: r2r.sh [workload...]
set -euo pipefail
cd "$(dirname "$0")/../.."
artifacts="${ONEECMA_ARTIFACTS:-${ONEECMA_HOME:-$HOME/oneecma}/artifacts}"
scripts="${ONEECMA_SHOOTOUT_OUT:-out/shootout}/scripts"
dotnet publish -c Release -r linux-x64 --self-contained false -p:PublishReadyToRun=true -p:ArtifactsPath="$artifacts-r2r/" \
  -o "$artifacts-r2r/publish" bench/OneEcma.Shootout/OneEcma.Shootout.csproj -v quiet -clp:NoSummary
workloads=("$@")
[ ${#workloads[@]} -gt 0 ] || workloads=(richards lodash react-ssr preact-dom vue data-grid)
run() { TZ=UTC dotnet "$1" child oneecma "$scripts/$2.js" 0 0 cold | sed 's/.*"loadMs":\([0-9.]*\),"firstMs":\([0-9.]*\).*/\1 \2/' | awk '{ print $1 + $2 }'; }
median() { printf '%s\n' "$@" | sort -g | sed -n 2p; }
for w in "${workloads[@]}"; do
  jit=(); r2r=()
  for _ in 1 2 3; do
    jit+=("$(run "$artifacts/bin/OneEcma.Shootout/release/shootout.dll" "$w")")
    r2r+=("$(run "$artifacts-r2r/publish/shootout.dll" "$w")")
  done
  echo "$w: JIT $(median "${jit[@]}") ms, ReadyToRun $(median "${r2r[@]}") ms"
done
