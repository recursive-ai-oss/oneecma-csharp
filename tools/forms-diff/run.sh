#!/usr/bin/env bash
# Runs with and without the compiler's forms (fused and operand-addressed instructions) and fails on any difference.
# Run from anywhere. Steps, all by default: test262 programs suite fuzz. Each stands alone, so a run can be split.
#   ONEECMA_ARTIFACTS  build output and logs (default: <repo>/artifacts)
#   JOBS               parallel test262 tests (default: 8)
#   FUZZ_SECONDS       length of the fuzz step (default: 420)
#   STEP_PROGRAMS      random programs of the forms the suite step compares (default: 200)
set -uo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$root"
export ONEECMA_ARTIFACTS="${ONEECMA_ARTIFACTS:-$root/artifacts}"
out="$ONEECMA_ARTIFACTS/forms-diff"
mkdir -p "$out"
steps=("$@")
[ ${#steps[@]} -gt 0 ] || steps=(test262 programs suite fuzz)
jobs="${JOBS:-8}"
# Interpreter only and the shipped settings, each with and without forms. All are compared with the first.
tiers=interp,interp-plain,default,default-plain
failed=()

build() { dotnet build -c Release -v quiet --nologo "$1" >"$out/build.log" 2>&1 || { tail -30 "$out/build.log"; exit 2; }; }
bin() { echo "$ONEECMA_ARTIFACTS/bin/$1/release/$2"; }

step() {
  local name="$1" start=$SECONDS
  shift
  if "$@" >"$out/$name.log" 2>&1; then echo "$name: same ($((SECONDS - start)) s)"; else echo "$name: FAILED ($((SECONDS - start)) s), see $out/$name.log"; failed+=("$name"); fi
  tail -45 "$out/$name.log"
}

for s in "${steps[@]}"; do
  case "$s" in
    test262)
      tools/test262/fetch.sh || exit 2
      build tools/OneEcma.Test262
      step test262 "$(bin OneEcma.Test262 oneecma-test262)" --tiers "$tiers" --jobs "$jobs" --quiet --failures "$out/test262-differences.txt"
      ;;
    programs)
      # The error golden scripts and the scripts written for the forms; jit leaves compiled code into the middle of sequences.
      build tools/OneEcma.Test262
      step programs "$(bin OneEcma.Test262 oneecma-test262)" --programs --tiers "$tiers,jit,jit-plain,jit-wrong,jit-wrong-plain" testdata/golden testdata/forms
      ;;
    suite)
      # The whole unit suite, golden reports byte for byte among it, in the four arms.
      build tests/OneEcma.Tests
      step random-programs env ONEECMA_STEP_PROGRAMS="${STEP_PROGRAMS:-200}" "$(bin OneEcma.Tests OneEcma.Tests)" -class '*FormsSwitchTests'
      for plain in 0 1; do
        step "suite-default-plain$plain" env ONEECMA_PLAIN=$plain "$(bin OneEcma.Tests OneEcma.Tests)"
        step "suite-interp-plain$plain" env ONEECMA_PLAIN=$plain ONEECMA_COMPILE_AFTER=0 "$(bin OneEcma.Tests OneEcma.Tests)" -class '*Golden*' -class '*DiagnosticJsonTests' -class '*DiagnosticsCoreTests'
      done
      ;;
    fuzz)
      build fuzz/OneEcma.Fuzz
      seeds=(testdata/forms testdata/golden testdata/fuzz-seeds)
      suite="${ONEECMA_TEST262:-${ONEECMA_HOME:-$HOME/oneecma}/test262/$(head -n1 tools/test262/pin.txt | tr -d '[:space:]')}"
      [ -d "$suite/test/language/expressions" ] && seeds+=("$suite/test/language/expressions" "$suite/test/language/statements")
      step fuzz "$(bin OneEcma.Fuzz OneEcma.Fuzz)" forms "${FUZZ_SECONDS:-420}" "$out/findings" 1 "${seeds[@]}"
      ;;
    *)
      echo "unknown step $s" >&2
      exit 2
      ;;
  esac
done

if [ ${#failed[@]} -gt 0 ]; then echo "forms-diff FAILED: ${failed[*]}"; exit 1; fi
echo "forms-diff: no differences"
