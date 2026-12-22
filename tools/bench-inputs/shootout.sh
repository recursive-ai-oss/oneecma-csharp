#!/usr/bin/env bash
# Reproduces the engine comparison table on a Linux machine with the .NET SDK: fetches the pinned inputs and Node, builds the
# runner and runs it. Arguments are passed to the runner (see bench/OneEcma.Shootout). Results land in $ONEECMA_SHOOTOUT_OUT.
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
export ONEECMA_ARTIFACTS="${ONEECMA_ARTIFACTS:-${ONEECMA_HOME:-$HOME/oneecma}/artifacts}"
"$root/tools/bench-inputs/fetch.sh"
export ONEECMA_NODE="$("$root/tools/node/install.sh" | tail -1)"
dotnet build -c Release -v quiet -clp:NoSummary "$root/bench/OneEcma.Shootout/OneEcma.Shootout.csproj"
out="${ONEECMA_SHOOTOUT_OUT:-$root/out/shootout}"
machine() {
  echo "cpu: $(lscpu | sed -n 's/^Model name: *//p'), $(nproc) processors; load: $(cut -d' ' -f1-3 /proc/loadavg)"
}
echo "before: $(machine)"
echo "dotnet $(dotnet --version), node $("$ONEECMA_NODE" --version)"
"$ONEECMA_ARTIFACTS/bin/OneEcma.Shootout/release/shootout" --out "$out" "$@"
echo "after: $(machine)"
