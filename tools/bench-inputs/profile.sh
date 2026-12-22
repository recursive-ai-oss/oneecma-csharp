#!/usr/bin/env bash
# Self time of this engine's steady loop by method, with Linux perf. Run shootout.sh first (it builds the runner and writes the
# scripts), then: profile.sh <workload>...   One text file per workload lands in out/prof.
cd "$(dirname "$0")/../.."
dll="${ONEECMA_ARTIFACTS:-${ONEECMA_HOME:-$HOME/oneecma}/artifacts}/bin/OneEcma.Shootout/release/shootout.dll"
scripts="${ONEECMA_SHOOTOUT_OUT:-out/shootout}/scripts"
mkdir -p out/prof
for w in "$@"; do
  delay=3000; warm=1000; measure=9000; limit=45
  case $w in zlib) delay=500; limit=50;; mandreel) delay=12000;; typescript) delay=8000;; esac
  TMPDIR=/tmp DOTNET_PerfMapEnabled=1 DOTNET_EnableWriteXorExecute=0 TZ=UTC timeout -s INT $limit perf record -q -F 499 -D $delay -o out/prof/$w.data -- dotnet $dll child oneecma "$scripts/$w.js" $warm $measure > out/prof/$w.run 2>&1
  perf report -i out/prof/$w.data --no-children --sort dso,symbol --stdio --percent-limit 0.15 2>/dev/null | grep '%' | sed 's/  */ /g' | cut -c1-260 > out/prof/$w.txt
  rm -f out/prof/$w.data
  echo "$w $(wc -l < out/prof/$w.txt) $(grep -c . out/prof/$w.run)"
done
