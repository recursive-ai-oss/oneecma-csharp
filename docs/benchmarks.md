# Benchmarks

This page records how speed is measured and the numbers of each release, against Jint (a .NET interpreter) and Node.

## What is measured

Every row evaluates one plain script on a **fresh engine** per iteration, on this engine and on Jint, so realm creation, parsing, compilation and execution are all inside the number. Rows:

| Row | Script |
|---|---|
| `startup` | `1 + 1` on a fresh engine: engine creation, parse, compile, run and `ToString` of the result, so it is the cost of the first and smallest use of an engine, not of creation alone. Creation alone is its own benchmark class, `EngineCreationBenchmarks` (`new ScriptEngine()` and `new Jint.Engine()`, nothing else) |
| `realistic` | a few lines of the kind a tool script is made of: build records, `map`/`filter`/`reduce`, a template string, `toFixed`, `JSON.stringify`/`parse`, `Math.max` with a spread. It reaches the Array, Iterator, Number, Math and JSON built-ins once each, so it shows what an engine costs to set up for real use, as opposed to the empty script of `startup` and the long loops of the kernels |
| `fib25`, `loops`, `props`, `closures`, `strings`, `vectors`, `calc`, `qsort`, `throws` | small kernels (`BenchScripts.cs`) |
| `lodash` | lodash 4.18.1 (`lodash.js`, unminified) loaded, then a utility workload: `groupBy`/`mapValues`/`orderBy`, `uniq`/`flatMap`, `chunk`, `camelCase`/`kebabCase`/`startCase`, `cloneDeep`, `merge`, `isEqual`, `template` (compiled with the `Function` constructor) over 1000 records; the result is the JSON of everything computed |
| `preact` | preact 11.0.2 `dist/preact.mjs` (the minified bundle; its trailing `export{…}` list becomes an object so a plain script can run it). The workload builds a 300-row table with `h`, a class component and function components, `cloneElement` and `toChildArray`, and serializes it to HTML with a small serializer of ours. preact has no string renderer in the core package and its DOM renderer needs a `document`, so the real library is exercised without one |
| `react-ssr` | react 19.3.1 and react-dom 19.3.1 production builds (`react.production.js`, `react-dom.production.js`, `react-dom-server-legacy.browser.production.js`) behind a three-line CommonJS loader, then `bench/inputs/react-ssr-app.js`: `renderToString` of a 300-row product table, plus a second `renderToStaticMarkup` of a 40-row table. Two renders, the full page and a fragment, is what a server does for one request with a partial; the legacy browser build is the synchronous string renderer |

Why a minified-bundle row on preact: jQuery needs a DOM to load, and preact is one dependency-free minified file.

**Correctness first.** The bundle rows return a string. Before a row is timed, the same script runs in the pinned Node (v24.22.1, in a fresh `vm` context, so no `require`/`process`/timers leak in) and both engines must produce the **same string byte for byte**: 1968 characters of JSON for lodash, 56,424 characters of HTML for preact and 66,963 for React. A mismatch stops the row. `OneEcma.Benchmarks verify` runs that check for every row without timing.

## Method

- BenchmarkDotNet 0.15.8, `[SimpleJob(warmupCount: 2, iterationCount: 8)]`, `[MemoryDiagnoser]`, Release build, default launch (one process per row and engine).
- Run BenchmarkDotNet with the working directory set to `bench/OneEcma.Benchmarks`: it looks for the project file in the current directory when it builds each row's child process. Point `ONEECMA_ARTIFACTS` outside the checkout.
- Jint 4.17.0 is the baseline (`Ratio` = this engine's mean ÷ Jint's mean). Jint is referenced only by the benchmark project.
- Peak resident memory: one fresh-engine run of the row per process under `/usr/bin/time -v` (`OneEcma.Benchmarks once <engine> <row>`).
- Inputs are fetched by `tools/bench-inputs/fetch.sh` at pinned versions with their SHA-256 and never committed. `tools/bench-inputs/run-suite.sh` runs the whole suite and the memory pass and samples the load average and the busiest processes every 20 s into a log.
- The machine is shared. A timing run takes an exclusive benchmark lock on it, checked atomically at the start of the job, and is repeated if the load log shows an overlapping heavy job. The lock stops other benchmarks, not other people's small jobs, so the load log is part of the record.

## Release 1.4.0 (fast mode, the default)

One run with the machine to itself, Ryzen 9 7950X3D, 16 cores / 32 threads, Linux x64, .NET SDK 10.0.403 / runtime 10.0.14, BenchmarkDotNet 0.15.8, Jint 4.17.0; load average (1 min) 1.0-2.3. `lodash`, `preact`, `react-ssr` and `realistic` gave the same output as Node v24.22.1, byte for byte. Ratio is this engine / Jint; lower is better. Fast mode compiles hot code; friendly mode always interprets. The rows were timed on the release candidate; `startup`, `realistic` and engine creation were timed again, in the same way, after its last fix, which made starting an engine cheaper.

Fresh engine per run, 8 iterations after 2 warm-ups:

| Row | Jint mean | Fast mode mean | Ratio | Friendly mode ratio | Jint alloc | Fast alloc |
|---|---:|---:|---:|---:|---:|---:|
| startup | 1.51 us | 1.12 us | **0.74** | 0.75 | 9.7 KB | 6.2 KB |
| realistic | 28.12 us | 26.03 us | **0.93** | 0.92 | 71 KB | 65 KB |
| fib25 | 29.4 ms | 7.55 ms | **0.26** | 0.60 | 42 KB | 27 KB |
| loops | 63.1 ms | 5.00 ms | **0.08** | 0.71 | 89.4 MB | 19 KB |
| props | 52.9 ms | 9.25 ms | **0.17** | 0.69 | 41.7 MB | 25 KB |
| closures | 36.8 ms | 13.9 ms | **0.38** | 0.83 | 5.3 MB | 4.9 MB |
| strings | 2.82 ms | 1.63 ms | **0.58** | 1.09 | 4.5 MB | 2.7 MB |
| vectors | 86.0 ms | 22.0 ms | **0.26** | 0.51 | 68.2 MB | 27.5 MB |
| calc | 108.6 ms | 30.1 ms | **0.28** | 0.47 | 7.0 MB | 525 KB |
| qsort | 101.9 ms | 11.5 ms | **0.11** | 0.49 | 27.9 MB | 2.1 MB |
| throws | 30.6 ms | 5.60 ms | **0.18** | 0.22 | 14.3 MB | 22.9 MB |
| lodash | 183.6 ms | 71.4 ms | **0.39** | 0.48 | 39.4 MB | 23.6 MB |
| preact | 21.3 ms | 10.8 ms | **0.51** | 0.52 | 12.7 MB | 10.3 MB |
| react-ssr | 53.3 ms | 23.2 ms | **0.44** | 0.48 | 17.8 MB | 9.0 MB |
| engine creation | 0.84 us | 0.21 us | **0.25** | - | 7.7 KB | 2.5 KB |

Platform objects, with the same warm-up for both engines (see "Why the platform rows need a long warm-up"):

| Row | Engine | Jint mean | Fast mode mean | +/- error | Ratio | Jint alloc | Fast alloc |
|---|---|---:|---:|---:|---:|---:|---:|
| accessor read | long-lived | 7.08 ms | 2.64 ms | 0.04 ms | **0.37** | 2.7 MB | 9.6 KB |
| method call | long-lived | 11.8 ms | 4.29 ms | 0.23 ms | **0.36** | 2.7 MB | 11 KB |
| indexed read | long-lived | 24.6 ms | 7.59 ms | 0.05 ms | **0.31** | 35.6 MB | 14 KB |
| accessor read | fresh | 7.29 ms | 3.59 ms | 0.02 ms | **0.49** | 2.7 MB | 544 KB |
| method call | fresh | 11.9 ms | 5.70 ms | 0.15 ms | **0.48** | 2.7 MB | 609 KB |
| indexed read | fresh | 29.7 ms | 12.7 ms | 0.07 ms | **0.43** | 35.6 MB | 1.6 MB |

## Against other engines on larger programs

The page above times small scripts. This section compares the engine with Jint and Node on the Octane programs and on published npm bundles. The run had the machine to itself.

Reproduce it on a Linux machine with the .NET SDK (about 10 minutes):

```
tools/bench-inputs/shootout.sh                      # everything
tools/bench-inputs/shootout.sh --workloads vue,octane --engines node,oneecma
tools/bench-inputs/profile.sh crypto vue            # perf self time of this engine's steady loop, after shootout.sh
```

**Method** (`bench/OneEcma.Shootout`):

- Each workload is one plain script, assembled from the fetched files and a small driver, so every engine runs the same text. Each engine runs it in its own process with `TZ=UTC`.
- A workload's result is correct only if it is the string Node produces; Octane programs also run their own checks, and for `zlib`, which checks nothing, the driver compares how much of its memory it wrote. A failure or a timeout (45 s per process here) is a row saying so.
- *Cold* is engine creation, load and the first run, inside a fresh process: the median of 3 processes. It includes the runtime compiling the engine itself, and excludes process start.
- *Steady* is the median run in one long-lived engine after at least 2 runs and 2 s of warm-up, measured for 3 s (at least 3 runs).
- This engine runs in fast mode with recording on (the default) and its fuel and allocation limits lifted, because both are totals over the engine's lifetime. Jint runs with its defaults. `node-jitless` is Node with `--jitless`: a mature pure interpreter.
- Peak memory is the process's high-water mark over the whole measurement, so engines that fit more runs into the time can show more.
- Inputs, all run only and never committed: the Octane programs at commit 570ad1c; lodash 4.18.1, moment 2.31.0, date-fns 4.4.0, d3 7.9.2, three 0.188.0, mathjs 15.3.0, marked 18.4.2, highlight.js 11.13.0, preact 11.0.2, vue 3.5.48, react, react-dom 19.3.1 and scheduler 0.28.0. The UI libraries render into a small DOM stand-in (`workloads/dom.js`).

**This run:** the 1.4.0 release candidate before that fix, AMD Ryzen 9 7950X3D (16 cores, 32 threads), Linux x64, nothing else running; .NET SDK 10.0.403 / runtime 10.0.14, Jint 4.17.0, Node v24.22.1.

In the geometric mean this engine takes 0.47 of Jint's time for the first run and 0.28 once warm, over the 27 programs both complete. Node, which compiles to machine code in several tiers, is about 19 times faster in both.

**Jint has no valid `zlib` row.** It ends that program early and without an error, after 124 thousand loop turns where Node and this engine both run 30.7 million (counted with counters added to the program). The program prints nothing and its own checks don't notice, so the runner reported success; it now compares the program's memory and reports this. An earlier version of this page took Jint's time as real and called this engine slower on `zlib`.

**Cold: engine creation, load and first run (ms)**

| Workload | node | node-jitless | jint | oneecma |
|---|---:|---:|---:|---:|
| richards | 2.3 | 3.2 | 169.9 | 124.5 |
| deltablue | 6.6 | 5.2 | 216.7 | 139.0 |
| crypto | 8.0 | 66.0 | 996.4 | 521.2 |
| raytrace | 9.0 | 15.4 | 499.2 | 277.6 |
| earley-boyer | 18.3 | 37.1 | 1027.7 | 463.2 |
| regexp | 32.7 | 67.7 | 1462.1 | 935.0 |
| splay | 41.8 | 77.4 | 962.3 | 499.6 |
| navier-stokes | 11.4 | 55.4 | 753.3 | 288.6 |
| pdfjs | 67.7 | 114.6 | 1969.7 | 697.7 |
| mandreel | 214.1 | 1808.5 | 16069.5 | 4442.0 |
| gameboy | 62.2 | 269.9 | 2569.1 | 1063.3 |
| code-load | 5.7 | 6.2 | 232.1 | 184.4 |
| box2d | 39.7 | 84.3 | 1166.5 | 374.8 |
| zlib | 169.8 | 4898.1 | incomplete | 10131.5 |
| typescript | 290.0 | 744.8 | 5720.8 | 2559.8 |
| lodash | 22.2 | 32.7 | 913.7 | 371.6 |
| moment | 17.8 | 27.7 | 859.1 | 337.8 |
| date-fns | 11.3 | 12.7 | 356.3 | 247.2 |
| d3 | 19.7 | 21.1 | 391.6 | 256.0 |
| three-math | 16.2 | 22.3 | 530.5 | 243.4 |
| mathjs | 73.8 | 91.8 | 1749.0 | 705.1 |
| marked | 32.0 | 46.8 | 809.1 | 343.2 |
| highlight | 31.2 | 32.6 | 881.5 | 384.7 |
| preact-dom | 36.5 | 70.7 | 1671.4 | 729.8 |
| vue | 44.0 | 90.5 | 1958.0 | 842.3 |
| react-client | 41.0 | 77.8 | 1573.0 | 583.9 |
| react-ssr | 11.4 | 13.7 | 432.6 | 232.3 |
| data-grid | 19.1 | 24.9 | 804.0 | 328.2 |

Geometric mean, oneecma / other: node 19.27 (28 rows); node-jitless 9.40 (28 rows); jint 0.47 (27 rows);

**Steady state: median run in a warmed, long-lived engine (ms)**

| Workload | node | node-jitless | jint | oneecma |
|---|---:|---:|---:|---:|
| richards | 0.05 | 1.41 | 10.06 | 2.41 |
| deltablue | 0.04 | 2.40 | 17.98 | 5.58 |
| crypto | 1.58 | 65.17 | 419.87 | 126.03 |
| raytrace | 0.44 | 10.02 | 85.09 | 34.76 |
| earley-boyer | 2.20 | 26.38 | 358.51 | 96.48 |
| regexp | 5.32 | 23.06 | 231.98 | 80.20 |
| splay | 2.10 | 8.33 | 50.65 | 11.34 |
| navier-stokes | 2.46 | 49.82 | 293.68 | 19.50 |
| pdfjs | 9.14 | 66.74 | 446.27 | 94.16 |
| mandreel | 16.55 | 950.93 | 8508.92 | 1701.19 |
| gameboy | 14.59 | 184.54 | 1229.04 | 275.17 |
| code-load | 2.76 | 2.74 | 5.32 | 3.17 |
| box2d | 2.43 | 67.50 | 396.35 | 71.76 |
| zlib | 90.57 | 4629.78 | incomplete | 9643.17 |
| typescript | 124.56 | 687.55 | 5019.10 | 1586.17 |
| lodash | 2.65 | 18.18 | 177.99 | 41.70 |
| moment | 3.73 | 16.68 | 136.63 | 47.77 |
| date-fns | 1.71 | 4.90 | 31.72 | 14.81 |
| d3 | 0.70 | 3.28 | 23.47 | 6.95 |
| three-math | 0.54 | 7.45 | 55.91 | 9.30 |
| mathjs | 2.91 | 11.63 | 105.52 | 38.73 |
| marked | 3.26 | 17.29 | 108.30 | 40.03 |
| highlight | 3.92 | 12.51 | 106.90 | 47.13 |
| preact-dom | 9.12 | 55.80 | 635.93 | 146.33 |
| vue | 12.46 | 64.53 | 667.27 | 202.55 |
| react-client | 5.10 | 53.78 | 426.82 | 84.85 |
| react-ssr | 0.54 | 5.35 | 45.04 | 12.76 |
| data-grid | 3.35 | 13.25 | 109.86 | 47.24 |

Geometric mean, oneecma / other: node 19.19 (28 rows); node-jitless 2.07 (28 rows); jint 0.28 (27 rows);

**Peak resident memory (MB)**

| Workload | node | node-jitless | jint | oneecma |
|---|---:|---:|---:|---:|
| richards | 60 | 49 | 85 | 86 |
| deltablue | 72 | 53 | 115 | 118 |
| crypto | 62 | 49 | 113 | 77 |
| raytrace | 93 | 63 | 116 | 118 |
| earley-boyer | 193 | 178 | 136 | 133 |
| regexp | 100 | 56 | 134 | 133 |
| splay | 358 | 442 | 369 | 400 |
| navier-stokes | 61 | 62 | 118 | 77 |
| pdfjs | 746 | 324 | 218 | 246 |
| mandreel | 117 | 98 | 363 | 333 |
| gameboy | 265 | 154 | 162 | 164 |
| code-load | 742 | 733 | 581 | 380 |
| box2d | 201 | 202 | 126 | 142 |
| zlib | 97 | 97 | incomplete | 95 |
| typescript | 503 | 308 | 580 | 555 |
| lodash | 200 | 116 | 152 | 150 |
| moment | 126 | 118 | 128 | 139 |
| date-fns | 122 | 119 | 129 | 140 |
| d3 | 279 | 205 | 142 | 142 |
| three-math | 137 | 182 | 142 | 152 |
| mathjs | 153 | 142 | 166 | 164 |
| marked | 198 | 180 | 163 | 155 |
| highlight | 196 | 182 | 150 | 145 |
| preact-dom | 260 | 188 | 160 | 167 |
| vue | 290 | 233 | 182 | 205 |
| react-client | 202 | 184 | 162 | 167 |
| react-ssr | 191 | 174 | 141 | 154 |
| data-grid | 197 | 183 | 141 | 129 |

Geometric mean, oneecma / other: node 0.91 (28 rows); node-jitless 1.10 (28 rows); jint 0.97 (27 rows);

**Allocated per steady run (MB)**

| Workload | jint | oneecma |
|---|---:|---:|
| richards | 0.05 | 0.01 |
| deltablue | 0.69 | 0.42 |
| crypto | 294.08 | 0.16 |
| raytrace | 46.34 | 20.46 |
| earley-boyer | 179.33 | 39.76 |
| regexp | 62.50 | 43.05 |
| splay | 9.32 | 2.54 |
| navier-stokes | 196.94 | 0.01 |
| pdfjs | 203.90 | 74.83 |
| mandreel | 4213.12 | 0.12 |
| gameboy | 332.73 | 13.86 |
| code-load | 5.01 | 4.35 |
| box2d | 132.45 | 7.15 |
| zlib | incomplete | 0.33 |
| typescript | 614.41 | 173.77 |
| lodash | 33.03 | 15.33 |
| moment | 37.82 | 18.16 |
| date-fns | 14.50 | 6.67 |
| d3 | 7.39 | 3.64 |
| three-math | 24.32 | 2.21 |
| mathjs | 31.78 | 14.88 |
| marked | 132.10 | 109.09 |
| highlight | 78.02 | 67.05 |
| preact-dom | 232.82 | 51.42 |
| vue | 209.96 | 46.94 |
| react-client | 52.88 | 19.31 |
| react-ssr | 12.16 | 4.42 |
| data-grid | 42.37 | 25.57 |

Geometric mean, oneecma / other: jint 0.13 (27 rows);

**Garbage collection pauses in steady state (% of time)**

| Workload | jint | oneecma |
|---|---:|---:|
| richards | 0 | 0 |
| deltablue | 0 | 0 |
| crypto | 0 | 0 |
| raytrace | 0 | 0 |
| earley-boyer | 6 | 5 |
| regexp | 0 | 0 |
| splay | 5 | 20 |
| navier-stokes | 10 | 0 |
| pdfjs | 3 | 5 |
| mandreel | 0 | 0 |
| gameboy | 0 | 0 |
| code-load | 43 | 20 |
| box2d | 3 | 0 |
| zlib | incomplete | 0 |
| typescript | 7 | 13 |
| lodash | 4 | 7 |
| moment | 0 | 1 |
| date-fns | 0 | 0 |
| d3 | 1 | 1 |
| three-math | 3 | 0 |
| mathjs | 1 | 1 |
| marked | 7 | 7 |
| highlight | 5 | 7 |
| preact-dom | 15 | 10 |
| vue | 7 | 7 |
| react-client | 4 | 3 |
| react-ssr | 3 | 1 |
| data-grid | 10 | 9 |

Geometric mean, oneecma / other: jint 0.84 (23 rows);

### Where the time went before the compiled tier (indicative)

Measured during the work on 1.4.0, before hot code was compiled. The other tables above are from the release.

Self time of this engine while it runs each workload repeatedly, sampled with `perf` at 499 Hz (`profile.sh`, then `profile-summary.py`), as percentages of all samples. Ryzen 9 7950X3D, 4 processors, .NET runtime 10.0.14, shared machine. For `zlib` and the other slow programs the window is mostly the first run.

- **dispatch**: the interpreter loop, including whatever is inlined into it (arithmetic, comparisons, stack moves).
- **barrier**: the garbage collector's write barrier, paid whenever a reference is stored into a heap object; every value pushed on the interpreter stack carries one.
- **property**: shape lookup, named and indexed property reads and writes, global loads.
- **gc** includes zeroing memory for new allocations; **calls** is frame setup and teardown; **listed** is the share held by methods above the 0.15% cut-off, so the rest of each row is spread over many small methods.

| workload | dispatch | calls | property | operators | typedarray | builtins | regexp | barrier | gc | compile | netjit | runtime | listed |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| box2d | 60 | 3 | 4 | 1 | 0 | 0 | 0 | 24 | 1 | 0 | 0 | 0 | 95 |
| code-load | 2 | 0 | 2 | 0 | 0 | 1 | 0 | 2 | 5 | 40 | 0 | 12 | 72 |
| crypto | 59 | 1 | 29 | 4 | 0 | 0 | 0 | 7 | 0 | 0 | 0 | 0 | 99 |
| d3 | 43 | 7 | 7 | 3 | 0 | 3 | 0 | 16 | 3 | 0 | 0 | 1 | 89 |
| data-grid | 23 | 3 | 19 | 1 | 0 | 3 | 0 | 8 | 4 | 0 | 0 | 8 | 76 |
| date-fns | 26 | 3 | 14 | 4 | 0 | 6 | 10 | 10 | 6 | 0 | 0 | 1 | 87 |
| deltablue | 46 | 15 | 8 | 1 | 0 | 0 | 0 | 26 | 0 | 0 | 0 | 0 | 98 |
| earley-boyer | 41 | 7 | 19 | 6 | 0 | 0 | 0 | 16 | 1 | 0 | 0 | 0 | 93 |
| gameboy | 32 | 2 | 55 | 0 | 2 | 0 | 0 | 5 | 0 | 0 | 0 | 0 | 98 |
| highlight | 25 | 4 | 9 | 1 | 0 | 3 | 12 | 10 | 9 | 0 | 0 | 1 | 84 |
| lodash | 43 | 9 | 7 | 3 | 0 | 1 | 0 | 19 | 2 | 0 | 0 | 1 | 88 |
| mandreel | 66 | 2 | 15 | 4 | 4 | 0 | 0 | 8 | 0 | 0 | 0 | 0 | 99 |
| marked | 31 | 3 | 6 | 1 | 0 | 0 | 16 | 12 | 9 | 0 | 0 | 1 | 84 |
| mathjs | 39 | 8 | 13 | 2 | 0 | 1 | 0 | 10 | 4 | 0 | 0 | 1 | 84 |
| moment | 39 | 7 | 11 | 3 | 0 | 1 | 2 | 14 | 3 | 0 | 0 | 0 | 88 |
| navier-stokes | 81 | 0 | 7 | 0 | 0 | 0 | 0 | 10 | 0 | 0 | 0 | 1 | 98 |
| pdfjs | 53 | 3 | 7 | 4 | 2 | 0 | 0 | 17 | 2 | 0 | 0 | 1 | 92 |
| preact-dom | 48 | 3 | 12 | 3 | 0 | 0 | 0 | 12 | 1 | 0 | 0 | 0 | 83 |
| raytrace | 30 | 11 | 20 | 4 | 0 | 0 | 0 | 11 | 6 | 0 | 0 | 1 | 90 |
| react-client | 56 | 4 | 5 | 3 | 0 | 0 | 0 | 19 | 1 | 0 | 0 | 0 | 91 |
| react-ssr | 51 | 7 | 5 | 4 | 0 | 1 | 0 | 18 | 2 | 0 | 0 | 0 | 93 |
| regexp | 10 | 1 | 15 | 1 | 0 | 0 | 53 | 8 | 4 | 0 | 0 | 0 | 94 |
| richards | 66 | 12 | 3 | 3 | 0 | 0 | 0 | 10 | 0 | 0 | 0 | 0 | 98 |
| splay | 46 | 2 | 13 | 2 | 0 | 0 | 0 | 17 | 0 | 0 | 0 | 3 | 84 |
| three-math | 54 | 6 | 8 | 0 | 0 | 0 | 0 | 24 | 2 | 0 | 0 | 0 | 95 |
| typescript | 36 | 6 | 23 | 1 | 0 | 0 | 0 | 14 | 1 | 0 | 0 | 1 | 86 |
| vue | 41 | 6 | 9 | 3 | 0 | 0 | 0 | 14 | 2 | 0 | 0 | 2 | 81 |
| zlib | 69 | 0 | 9 | 9 | 4 | 0 | 0 | 8 | 0 | 0 | 0 | 0 | 99 |
| **mean** | 43.3 | 4.8 | 12.7 | 2.6 | 0.4 | 0.8 | 3.4 | 13.2 | 2.4 | 1.4 | 0.1 | 1.2 | 90 |

What stands out: dispatch is the largest share almost everywhere. The write barrier is 13% on average and about a quarter on `deltablue`, `box2d` and `three-math`. `gameboy` spends 40% in shape lookup because objects with many properties are in dictionary mode, which the inline caches skip. `regexp`, `marked`, `highlight` and `date-fns` have a visible regular-expression share, and only `code-load` is dominated by parsing and compiling.

### Cold start and ReadyToRun (indicative)

The cold numbers above include the runtime compiling the engine. ReadyToRun compiles it ahead of time, and it is something a host does when it publishes; the engine needs no change.

How these numbers were made, on linux-x64 with the .NET SDK 10.0.403 (`tools/bench-inputs/r2r.sh` repeats it after `shootout.sh`):

- The JIT column is the runner as `dotnet build -c Release` leaves it.
- The ReadyToRun column is `dotnet publish -c Release -r linux-x64 --self-contained false -p:PublishReadyToRun=true bench/OneEcma.Shootout/OneEcma.Shootout.csproj`, which compiles the runner and the engine assembly ahead of time. The shared framework is precompiled either way. Tiered compilation was left at its defaults in both.
- Each cell is the median of 3 fresh processes, the two builds started in turn: `dotnet shootout.dll child oneecma <script> 0 0 cold`, adding the reported load and first-run times. Process and runtime start are not in the number.

A host that publishes its own application the same way (`PublishReadyToRun` with a runtime identifier) gets the engine precompiled with it. The table predates the second, precompiled copy of the interpreter loop (see `docs/executor.md`).

A self-contained host can go further with `-p:PublishReadyToRunCrossgen2ExtraArgs=--opt-cross-module:*`, which also precompiles the framework's generic code over the engine's own types. Cold start of fresh processes with the precompiled loop, median of 7, indicative (Ryzen 9 7950X3D, 4 processors, shared machine, load about 23, .NET SDK 10.0.403, framework-dependent publish):

| Workload | ReadyToRun | with `--opt-cross-module` |
|---|---:|---:|
| richards | 59 ms | 46 ms |
| react-ssr | 152 ms | 126 ms |
| preact-dom | 790 ms | 670 ms |
| mathjs | 651 ms | 552 ms |

| Workload | JIT | ReadyToRun |
|---|---:|---:|
| richards | 123 ms | 72 ms |
| lodash | 398 ms | 254 ms |
| react-ssr | 251 ms | 145 ms |
| preact-dom | 1103 ms | 953 ms |
| vue | 1182 ms | 889 ms |
| data-grid | 471 ms | 321 ms |

What the engine still leaves to the runtime in a ReadyToRun process is, above all, framework generics over its own structs (`List<T>`, `Dictionary<K,V>`), which only `--opt-cross-module` compiles ahead. Where the engine could use a form the framework has precompiled (object keys, integer values, a class or its own struct instead of a tuple) it now does, which took a small server-rendering page from 440 to 332 methods compiled at run time. Fresh processes, ReadyToRun, median of 9, ms, indicative (Ryzen 9 7950X3D, 4 processors, shared machine, load about 20, .NET SDK 10.0.403):

| Workload | Before | After | Peak memory before | after |
|---|---:|---:|---:|---:|
| react-ssr | 124 | 103 | 66 MB | 64 MB |
| react-client | 403 | 384 | 151 MB | 147 MB |
| preact-dom | 484 | 471 | 134 MB | 130 MB |
| vue | 697 | 653 | 126 MB | 124 MB |
| a site's 39 scripts, load | 223 | 201 | 102 MB | 101 MB |
| a site's 54 scripts, load | 254 | 215 | 123 MB | 106 MB |

On pages of many scripts, a sampling profile of the load shows the runtime preparing methods (type loading, binding of precompiled code, compiling) and garbage collection, not the engine's own work, as the largest shares after the engine; a host can lower the first by publishing with `--opt-cross-module` (below).

## Release 1.3.0 against 1.2.0

Both releases were measured in one benchmark lease, one after the other, on the same machine: Ryzen 9 7950X3D, 16 cores / 32 threads, Linux x64, .NET SDK 10.0.403 / runtime 10.0.14, BenchmarkDotNet 0.15.8, Jint 4.17.0. Load average (1 min) was 1.4-6.1, sampled every 20 s. Each build ran its own benchmark project. The host API rows come from `HostApiBenchmarks`, which first shipped with 1.3.0. For the 1.2.0 column the same file was compiled against 1.2.0, without the `TryGetData` row, because that API is new. Ratios are against Jint, measured in the same run; lower is better.

**Fresh engines** (CHANGELOG 1.3.0 "Faster fresh engines"; 8 iterations, fast mode):

| Row | 1.2.0 | 1.3.0 | Change | 1.2.0 / Jint | 1.3.0 / Jint | 1.2.0 alloc | 1.3.0 alloc |
|---|---:|---:|---:|---:|---:|---:|---:|
| `realistic` | 29.10 us | 25.64 us | -12% | 0.96 | **0.87** | 71.4 KB | 60.3 KB |
| `startup` | 1.06 us | 1.05 us | no change | 0.66 | 0.66 | 5.3 KB | 5.4 KB |
| engine creation | 195 ns | 194 ns | no change | 0.23 | 0.22 | 2.45 KB | 2.19 KB |

The claim holds: a small script in a new engine runs about 12% faster and allocates about 15% less. Engine creation alone is the same speed, with 11% less allocation.

**Host operations** (CHANGELOG 1.3.0 "Cheaper host operations"; per operation, 100,000 per invocation, 5 warm-up and 30 measured iterations, fresh engine per iteration). "Unrecorded" means the record log is no longer replayable, so nothing is logged; "recording" is the default.

| Row | Mode | 1.2.0 mean | 1.3.0 mean | 1.2.0 alloc | 1.3.0 alloc |
|---|---|---:|---:|---:|---:|
| `JsRealm.Get` | unrecorded | 79 ns | 82 ns (median 48 ns) | 416 B | **0 B** |
| `JsRealm.Get` | recording | 145 ns | 138 ns | 554 B | **10 B** |
| `JsRealm.Call` | unrecorded | 181 ns | 149 ns | 944 B | 528 B |
| `JsRealm.Call` | recording | 262 ns | 265 ns | 1,089 B | 545 B |
| `JsRealm.Construct` | unrecorded | 230 ns | 209 ns | 1,096 B | 672 B |
| `JsRealm.Construct` | recording | 378 ns | 376 ns | 1,327 B | 775 B |
| `JsInterface.NewObject` | either | 164-172 ns | 172-174 ns | 364 B | 244 B |
| `JsRealm.TryGetData` | either | - | 69 ns | - | 0 B |

The allocation claim holds: every row allocates less, and a property read allocates nothing. Time is a different story. `Call` and `Construct` are 9-17% faster when unrecorded, and every other row is unchanged within its error; the unrecorded `Get` and `NewObject` rows have wide errors (bimodal), so read their medians. `Call` and `Construct` still allocate about 0.5 KB, which is the interpreter's own frame and argument setup, not the host API.

**Platform rows** (2.5 s warm-up for both engines, 15 warm-up and 30 measured iterations):

| Row | Engine | 1.2.0 | 1.3.0 | Change | 1.3.0 / Jint |
|---|---|---:|---:|---:|---:|
| accessor read | long-lived | 5.07 ms | 5.34 ms | +5% | 0.71 |
| method call | long-lived | 8.17 ms | 8.71 ms | +7% | 0.71 |
| indexed read | long-lived | 11.71 ms | 11.75 ms | no change | 0.41 |
| accessor read | fresh | 6.20 ms | 6.08 ms | -2% | 0.82 |
| method call | fresh | 10.29 ms | 10.57 ms | +3% | 0.88 |
| indexed read | fresh | 15.85 ms | 15.93 ms | no change | 0.51 |

In this run the long-lived accessor and method rows are 5-7% slower in 1.3.0 than in 1.2.0, beyond their errors (about 0.1-0.2 ms). 1.3.0 is still clearly ahead of Jint on every platform row. Allocation on the fresh indexed row dropped from 1.76 MB to 1.59 MB.

## Release 1.2.0 (fast mode, the default)

Two runs on a benchmark lease (the machine runs nothing else), Ryzen 9 7950X3D, 16 cores / 32 threads, Linux x64, .NET SDK 10.0.403 / runtime 10.0.14, BenchmarkDotNet 0.15.8, Jint 4.17.0. Load average (1 min) sampled every 20 s: 1.2-3.0 in the first run, 2.2-3.7 in the second. Every row passed the byte-for-byte check against Node v24.22.1 first. Ratio is this engine / Jint; lower is better.

Kernels and bundles, the release candidate before the platform warm-up change, which touched only the platform harness and one host-call recording path these rows don't use. Fresh engine per run, 8 iterations after 2 warm-ups:

| Row | Jint mean | Fast mode mean | Ratio | Friendly mode ratio | Jint alloc | Fast alloc |
|---|---:|---:|---:|---:|---:|---:|
| startup | 1.61 us | 1.02 us | **0.63** | 0.64 | 9.7 KB | 5.3 KB |
| fib25 | 31.3 ms | 14.7 ms | **0.47** | 0.63 | 42 KB | 25 KB |
| loops | 63.7 ms | 39.8 ms | **0.63** | 0.89 | 89.4 MB | 16 KB |
| props | 55.7 ms | 36.1 ms | **0.65** | 0.78 | 41.7 MB | 23 KB |
| closures | 38.9 ms | 28.1 ms | **0.72** | 0.93 | 5.3 MB | 4.9 MB |
| strings | 2.93 ms | 2.47 ms | **0.84** | 1.07 | 4.5 MB | 2.7 MB |
| vectors | 91.5 ms | 45.2 ms | **0.49** | 0.60 | 68.2 MB | 27.5 MB |
| calc | 115.3 ms | 51.2 ms | **0.44** | 0.49 | 7.0 MB | 0.5 MB |
| qsort | 109.1 ms | 44.6 ms | **0.41** | 0.48 | 27.9 MB | 2.1 MB |
| throws | 32.3 ms | 6.1 ms | **0.19** | 0.25 | 14.3 MB | 22.7 MB |
| lodash | 195.1 ms | 93.0 ms | **0.48** | 0.52 | 39.4 MB | 29.1 MB |
| preact | 21.6 ms | 15.0 ms | **0.70** | 0.70 | 12.7 MB | 19.3 MB |
| react-ssr | 55.7 ms | 29.3 ms | **0.53** | 0.58 | 17.8 MB | 13.5 MB |
| engine creation | 0.90 us | 0.20 us | **0.22** | - | 7.7 KB | 2.4 KB |

Platform rows and `realistic`, the release commit itself (second run). Both engines are built from the same benchmark project in the same process and get the same 2.5 s warm-up in `PlatformBenchmarks.Setup` before 15 warm-up and 30 measured iterations (see "Why the platform rows need a long warm-up"):

| Row | Engine | Jint mean | Fast mode mean | +/- error | Ratio | Jint alloc | Fast alloc |
|---|---|---:|---:|---:|---:|---:|---:|
| accessor read | long-lived | 7.48 ms | 5.23 ms | 0.03 ms | **0.70** | 2.75 MB | 8 KB |
| method call | long-lived | 12.45 ms | 8.23 ms | 0.07 ms | **0.66** | 2.75 MB | 9 KB |
| indexed read | long-lived | 28.76 ms | 11.60 ms | 0.07 ms | **0.40** | 35.6 MB | 12 KB |
| accessor read | fresh | 7.33 ms | 7.00 ms | 0.49 ms | **0.96** | 2.75 MB | 542 KB |
| method call | fresh | 11.49 ms | 9.85 ms | 0.08 ms | **0.86** | 2.75 MB | 607 KB |
| indexed read | fresh | 32.60 ms | 15.46 ms | 0.15 ms | **0.47** | 35.6 MB | 1.7 MB |
| `realistic` | fresh, 8 iterations | 28.86 us | 28.05 us | 0.39 us | **0.97** | 71.2 KB | 71.4 KB |

In fast mode this engine is ahead of Jint on every row, or level with it within the measurement error on two: the fresh-engine accessor read (0.96, with an error of 0.49 ms on a 7.0 ms mean) and `realistic` (0.97, with an error of 0.39 us on a 28 us mean). Every other row is clearly ahead. In friendly mode, `realistic` is 1.01 and its `strings` 1.07. The platform rows measure steady state. In the first quarter second of a process, before the runtime has tiered up the host-call path, this engine's platform calls are slower than Jint's.

## Results at 1.0.0

Machine: AMD Ryzen 9 7950X3D (16 cores, 32 threads), Linux x64, .NET SDK 10.0.402 / runtime 10.0.13, Node v24.22.1.

One run on the current engine. Load average 4.1 before, 3.4 after, 3.2-3.5 during (sampled every 20 s); the only other work on the machine was single-core background jobs (a compiler server, a compressor and a few `dotnet` processes at about one core each), so the run was not overlapped by a heavy job. Time per fresh-engine run; ratio is this engine / Jint.

| Row | Jint mean | This engine mean | +/- error | Ratio | Jint alloc | This engine alloc | Peak RSS Jint / ours |
|---|---:|---:|---:|---:|---:|---:|---|
| lodash | 199.2 ms | 123.0 ms | 3.4 ms | **0.62** | 39.4 MB | 36.0 MB | 95 / 98 MB |
| preact | 21.6 ms | 23.3 ms | 0.3 ms | **1.08** | 12.7 MB | 28.8 MB | 73 / 93 MB |
| react-ssr | 55.7 ms | 41.5 ms | 0.2 ms | **0.74** | 17.8 MB | 23.5 MB | 80 / 84 MB |
| startup | 1.65 us | 98.0 us | 1.2 us | 59.5 | 9.7 KB | 272 KB | - |
| fib25 | 31.9 ms | 23.4 ms | 0.3 ms | 0.73 | 42 KB | 0.29 MB | - |
| loops | 64.2 ms | 49.9 ms | 0.3 ms | 0.78 | 89.4 MB | 0.28 MB | - |
| props | 56.7 ms | 46.9 ms | 0.5 ms | 0.83 | 41.7 MB | 0.29 MB | - |
| closures | 38.2 ms | 53.4 ms | 1.5 ms | 1.40 | 5.3 MB | 5.1 MB | - |
| strings | 2.97 ms | 3.71 ms | 0.10 ms | 1.25 | 4.5 MB | 2.9 MB | - |
| vectors | 93.2 ms | 60.8 ms | 0.3 ms | 0.65 | 68.2 MB | 27.8 MB | - |
| calc | 113.1 ms | 75.3 ms | 1.0 ms | 0.67 | 7.0 MB | 0.77 MB | - |
| qsort | 108.2 ms | 76.6 ms | 0.4 ms | 0.71 | 27.9 MB | 2.3 MB | - |
| throws | 34.1 ms | 9.0 ms | 0.2 ms | 0.26 | 14.3 MB | 22.8 MB | - |

**Reading it:**
- Every row except `startup` is inside the 2x floor; the slowest is `closures` at 1.40x, and all three bundle rows are 0.62-1.08x.
- `startup` (as measured at that time, before built-ins became lazy) was engine creation: about 98 us and 272 KB per realm against about 1.6 us for Jint, whose built-ins are created lazily. The section at the end has the numbers with lazy built-ins.
- Peak resident memory is within 4-20 MB of Jint on the bundles.
- History: an earlier run on the engine before frame reuse, lazy function prototypes and ropes had `closures` at 2.2x, `strings` at 2.05x, react-ssr at 1.1-1.4x and `startup` at 132x.

## Caveats

- Absolute numbers depend on the machine; the ratios on the same run are what to compare. The CPU's reported frequency scaling was about 70 % during the run.
- Fresh-engine-per-iteration means the first execution of every piece of code is measured, including JIT effects in the host; steady-state throughput of a long-lived engine is better than these rows suggest for both engines.
- The preact row uses a serializer of ours rather than a DOM renderer; the React row uses the legacy synchronous renderer, not the streaming one.
- Eight iterations and two warm-ups can give wide errors on GC-heavy rows.

## Platform objects against Jint's CLR interop (indicative, superseded)

*Superseded by the platform rows in "Release 1.2.0" above: host-call recording was made cheaper and the rows are now measured after the runtime has tiered up. Kept for history.*

`PlatformBenchmarks` runs DOM-like host calls in a long-lived engine, 100,000 each: an accessor read, a method call and an indexed read of a list (the mini DOM's branded interface, prototype accessors and a legacy platform object, against Jint reading the same C# objects through its CLR interop). Machine: Ryzen 9 7950X3D, 32 logical cores, a shared Linux node at load 15-31 with its jobs at the lowest CPU priority, .NET 10.0.15, BenchmarkDotNet 0.15.8, Jint 4.17.0, 10 iterations after 2 warm-ups. This is not a quiet-machine run: compare the ratios, not the milliseconds.

| Row | Jint | OneEcma | Ratio | Jint alloc | OneEcma alloc |
|---|---|---|---|---|---|
| accessor read | 10.6 ms | 37.9 ms | 3.6 | 2.75 MB | 31.3 MB |
| method call | 14.0 ms | 46.5 ms | 3.3 | 2.75 MB | 40.5 MB |
| indexed read | 31.8 ms | 80.2 ms | 2.5 | 35.6 MB | 65.7 MB |

The engine is slower here than on the kernels above. Every platform call is a recorded host call (it is logged and its arguments are numbered so that a failed run can be replayed), which costs roughly 300 bytes and 250 ns per call; Jint's interop does no recording. Reducing that per-call cost, or skipping the log for calls that cannot affect a replay, is the next step for this row.

## Lazy built-ins: startup and realistic (indicative, one quiet node)

The realm creates built-ins by area when a script reaches them, and a method's function object when its key is first found (see `runtime.md`). Before and after on the same machine in the same session (Ryzen 9 7950X3D, load 1.5-4 before and after, .NET 10 runtime, BenchmarkDotNet 0.15.8 `[SimpleJob]`, Jint 4.17.0), a bench-class lease, so nothing else ran:

| Row | Jint | before | after | after / Jint | Jint alloc | before alloc | after alloc |
|---|---|---|---|---|---|---|---|
| `startup` | 1.57 us | 98.0 us | 2.45 us | 1.56 | 9.66 KB | 272 KB | 6.98 KB |
| `realistic` | 29.3 us | 133.7 us | 38.0 us | 1.30 | 71.2 KB | 340.9 KB | 119.2 KB |
| engine creation | 0.86 us | (not run) | 1.36 us | 1.58 | 7.73 KB | 273 KB | 3.13 KB |

`startup` allocates 28% less than Jint and `realistic` 67% more. Where `realistic` still spends: about 69 KB per run goes to parsing, compiling and running the four lines themselves (parse alone is 17 KB), which is Jint's whole budget, and about 50 KB to the built-ins the script reaches. The other rows are unchanged within run-to-run noise against the same tree without this change (`fib25` 0.73, `props` 0.83, `qsort` 0.66, `calc` 0.72, `closures` 0.99, `loops` 0.91, `vectors` 0.66, `lodash` 0.64, `preact` 1.06, `react-ssr` 0.76, `throws` 0.29, `strings` 1.30 against Jint).

### Shared layouts (indicative; shared node under load 27-44, so compare the ratios)

| Row | Jint | OneEcma | Ratio | Jint alloc | OneEcma alloc |
|---|---|---|---|---|---|
| `realistic` | 31.0 us | 32.7 us | 1.06 | 71.2 KB | 70.8 KB |
| `startup` | 2.00 us | 1.59 us | 0.79 | 9.66 KB | 5.05 KB |
| creation | 1.50 us | 0.41 us | 0.28 | 7.73 KB | 2.20 KB |

`realistic` went from 97 KB to 71 KB per run (about 26 KB came out of built-in setup), level with Jint on allocation and within noise of it on time.

### Why the platform rows need a long warm-up

A platform row runs once per BenchmarkDotNet iteration (`InvocationCount=1`), and one run takes 6 to 30 ms. The .NET tiered compiler starts promoting methods only after 100 ms without a new method being compiled, then counts 30 calls and recompiles in the background, so the host-call path stays in unoptimized code for roughly the first 250 ms. With `--warmupCount 15` that is the whole warm-up: the first dozen or two iterations of an accessor read took 17 ms and the rest 6.4 ms, which showed up as a bimodal mean and a standard deviation of 3 to 11 ms (the runs after that were steady, with the record log already closed or small). Jint's interop does not show it as much because its hot methods are small and get promoted earlier in the same window.

`PlatformBenchmarks.Setup` therefore runs every row on both engines for 2.5 seconds before measuring (rebuilding both engines each round when `Fresh` is true), so the measured iterations are steady state for both. `AggressiveOptimization` on the host-call path was tried and rejected: it removes the warm-up slope but also removes profile-guided recompilation, and the steady rows got 10 to 25% slower.

Indicative, `class: heavy` lease (8 cores) on the 7950X3D node, load 7 to 13 from other jobs, .NET 10.0.403, BenchmarkDotNet 0.15.8, Jint 4.17.0, `-f '*PlatformBenchmarks*' --warmupCount 15 --iterationCount 30`, mean (StdDev) in ms; two runs of the same tree:

| Row | Fresh | Jint | OneEcma | Ratio |
|---|---|---|---|---|
| accessor | False | 8.17 (0.18) / 8.80 (0.48) | 5.88 (0.25) / 5.77 (0.09) | 0.72 / 0.66 |
| method | False | 13.40 (0.48) / 13.35 (0.59) | 9.14 (0.23) / 9.28 (0.24) | 0.68 / 0.70 |
| indexed | False | 31.7 (0.5) / 35.2 (3.1) | 12.4 (0.3) / 13.0 (0.6) | 0.39 / 0.37 |
| accessor | True | 8.55 (0.36) / 8.82 (0.64) | 6.93 (0.30) / 6.62 (0.23) | 0.81 / 0.75 |
| method | True | 14.7 (1.8) / 13.4 (1.4) | 10.9 (0.40) / 10.9 (0.33) | 0.74 / 0.81 |
| indexed | True | 39.7 (5.1) / 39.6 (4.4) | 21.6 (4.0) / 19.2 (1.4) | 0.54 / 0.48 |

The `platform-seq <row> <runs> keep|fresh` command prints each run of one row in order, which is how the slope was found.
