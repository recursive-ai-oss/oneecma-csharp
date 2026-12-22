# TypeScript conformance runner

`tools/OneEcma.TsConformance` measures the TypeScript front-end against the TypeScript conformance tests and against a small corpus of published TypeScript packages. It is a measurement: nothing here fails a build.

```
tools/ts-conformance/fetch.sh          # conformance tests and baselines to ~/oneecma/typescript/<sha>
tools/ts-conformance/fetch-corpus.sh   # corpus packages to ~/oneecma/ts-corpus
dotnet build -c Release tools/OneEcma.TsConformance
oneecma-ts-conformance conformance ~/oneecma/typescript/<sha> --out report-conformance [filter ...]
oneecma-ts-conformance corpus ~/oneecma/ts-corpus --out report-corpus [filter ...]
```

Both scripts need git and take their destination from `ONEECMA_HOME` (default `$HOME/oneecma`) or `ONEECMA_TYPESCRIPT` / `ONEECMA_TS_CORPUS`. A filter is a path prefix under `tests/cases/conformance` (`types/tuple`) or a package name. Options: `--jobs n` worker processes, `--timeout seconds` per test (30; 180 for the corpus, where one file can pull in a whole package), `--heap-mb n` per worker (1024).

## Output

`summary.txt` and `summary.json` hold totals, counts per directory or package, skip reasons and ranked causes; `results.jsonl` holds one record per test. Results are ordered by path and carry no timings, so two runs over the same inputs give the same bytes unless a test is close to its time limit. Under load, a test near its limit can turn into a hang: compare runs on an idle machine.

## What is measured

- **parse.** The baselines do not say which stage reported an error, so codes in the TS1000 range count as grammar errors. `false-reject`: the parser reports an error and the baseline has no grammar error. `false-accept`: the baseline has one and neither the parser nor the checker reports anything. `deferred`: the parser accepts and only the checker complains.
- **check.** Our errors against the baseline's by file, line and code. A *false* error is one on a line where the baseline has none; *other-code* is the right line with a different code; *missed* is a baseline error we do not report.
- **run.** For tests whose check is clean, the lowered tree and the baseline's emitted JavaScript each run in a fresh engine. Console output, the way the run ended and the top-level bindings (or module exports) must agree. The emitted JavaScript is test data here.
- **failures.** `crash`, `hang`, `memory` and `internal` (the checker's own internal-error report) are counted apart. Each worker is a separate process with a heap limit, so a stack overflow costs one test.

One variant of a multi-valued test is measured: strict, the newest target and ES modules where offered. Tests needing settings the checker has no counterpart for (non-strict modes, `noLib`, JavaScript input) are skipped for the check and listed with the reason; they never count as passes.

## Corpus

`corpus.tsv` lists each package with its commit and licence. Test files are left out, and dependencies are not installed, so imports of other packages are reported as such. The packages compile cleanly with the reference compiler, so every error on them is a false one.
