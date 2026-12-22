# Benchmarks

Throughput is not the product, but it has a floor: real page scripts must stay usable. The floor is roughly **at most 2× Jint's time** on a small suite. This page records how the suite is run and the latest numbers.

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

## Against other engines on larger programs (indicative)

The page above times small scripts. This section compares the engine with Jint and Node on the Octane programs and on published npm bundles. The numbers are **indicative**: one run on a shared machine that other jobs were using, not an exclusive benchmark lease.

Reproduce it on a Linux machine with the .NET SDK (about 10 minutes):

```
tools/bench-inputs/shootout.sh                      # everything
tools/bench-inputs/shootout.sh --workloads vue,octane --engines node,oneecma
tools/bench-inputs/profile.sh crypto vue            # perf self time of this engine's steady loop, after shootout.sh
```

**Method** (`bench/OneEcma.Shootout`):

- Each workload is one plain script, assembled from the fetched files and a small driver, so every engine runs the same text. Each engine runs it in its own process with `TZ=UTC`.
- A workload's result is correct only if it is the string Node produces; Octane programs also run their own checks. A failure or a timeout (45 s per process here) is a row saying so. `zlib` on this engine timed out in its second run: its first run finished correctly in 20-22 s.
- *Cold* is engine creation, load and the first run, inside a fresh process: the median of 3 processes. It includes the runtime compiling the engine itself, and excludes process start.
- *Steady* is the median run in one long-lived engine after at least 2 runs and 2 s of warm-up, measured for 3 s (at least 3 runs).
- This engine runs in fast mode with recording on (the default) and its fuel and allocation limits lifted, because both are totals over the engine's lifetime. Jint runs with its defaults. `node-jitless` is Node with `--jitless`: a mature pure interpreter.
- Peak memory is the process's high-water mark over the whole measurement, so engines that fit more runs into the time can show more.
- Inputs, all run only and never committed: the Octane programs at commit 570ad1c; lodash 4.18.1, moment 2.31.0, date-fns 4.4.0, d3 7.9.2, three 0.188.0, mathjs 15.3.0, marked 18.4.2, highlight.js 11.13.0, preact 11.0.2, vue 3.5.48, react, react-dom 19.3.1 and scheduler 0.28.0. The UI libraries render into a small DOM stand-in (`workloads/dom.js`).

**This run:** AMD Ryzen 9 7950X3D, 4 processors granted, Linux x64, load average (1 min) 11.1 before and 4.2 after; .NET SDK 10.0.403 / runtime 10.0.14, Jint 4.17.0, Node v24.22.1.

**Cold: engine creation, load and first run (ms)**

| Workload | node | node-jitless | jint | oneecma |
|---|---:|---:|---:|---:|
| richards | 4.8 | 5.6 | 252.4 | 154.5 |
| deltablue | 4.0 | 5.7 | 268.4 | 157.1 |
| crypto | 10.8 | 70.1 | 1358.6 | 743.6 |
| raytrace | 9.7 | 21.6 | 619.6 | 376.9 |
| earley-boyer | 17.9 | 43.0 | 1157.5 | 540.7 |
| regexp | 38.1 | 76.0 | 1605.4 | 1042.5 |
| splay | 53.1 | 106.3 | 1089.5 | 1109.0 |
| navier-stokes | 16.5 | 58.9 | 931.9 | 431.6 |
| pdfjs | 75.9 | 131.0 | 2176.9 | 1119.8 |
| mandreel | 265.4 | 2062.8 | timeout | 10134.9 |
| gameboy | 70.7 | 322.7 | 2991.0 | 2876.6 |
| code-load | 7.0 | 8.3 | 330.4 | 237.6 |
| box2d | 76.4 | 214.1 | 1827.6 | 794.7 |
| zlib | 269.1 | 5546.9 | 2315.2 | timeout |
| typescript | 740.7 | 1446.6 | 6522.1 | 4002.0 |
| lodash | 23.6 | 32.8 | 963.8 | 389.9 |
| moment | 19.5 | 27.6 | 877.0 | 415.3 |
| date-fns | 11.5 | 14.0 | 395.7 | 275.7 |
| d3 | 20.0 | 26.0 | 431.5 | 293.8 |
| three-math | 17.5 | 22.9 | 562.8 | 288.2 |
| mathjs | 79.8 | 111.7 | 1470.9 | 980.5 |
| marked | 32.5 | 47.7 | 793.7 | 385.8 |
| highlight | 29.5 | 36.2 | 1211.2 | 474.7 |
| preact-dom | 37.5 | 74.9 | 1702.2 | 1081.8 |
| vue | 52.5 | 92.7 | 2580.8 | 1162.3 |
| react-client | 43.4 | 93.4 | 1759.4 | 850.3 |
| react-ssr | 13.1 | 14.1 | 586.2 | 272.9 |
| data-grid | 16.4 | 34.7 | 977.9 | 611.8 |

Geometric mean, oneecma / other: node 22.46 (27 rows); node-jitless 11.58 (27 rows); jint 0.57 (26 rows);

**Steady state: median run in a warmed, long-lived engine (ms)**

| Workload | node | node-jitless | jint | oneecma |
|---|---:|---:|---:|---:|
| richards | 0.05 | 1.45 | 11.59 | 5.19 |
| deltablue | 0.05 | 2.63 | 20.44 | 10.72 |
| crypto | 1.82 | 61.26 | 538.09 | 330.80 |
| raytrace | 0.52 | 12.12 | 99.69 | 70.43 |
| earley-boyer | 2.57 | 28.98 | 381.11 | 180.55 |
| regexp | 5.87 | 25.69 | 260.53 | 172.22 |
| splay | 2.50 | 10.06 | 64.26 | 41.06 |
| navier-stokes | 2.47 | 55.47 | 375.73 | 148.06 |
| pdfjs | 11.28 | 80.61 | 562.60 | 310.10 |
| mandreel | 19.54 | 1064.09 | timeout | 5025.28 |
| gameboy | 17.86 | 216.33 | 1454.34 | 1412.91 |
| code-load | 3.38 | 3.37 | 9.64 | 5.69 |
| box2d | 4.63 | 197.51 | 691.64 | 342.41 |
| zlib | 103.73 | 5451.78 | 1923.15 | timeout |
| typescript | 342.93 | 1278.80 | 6459.39 | 3133.25 |
| lodash | 2.87 | 19.47 | 194.38 | 90.02 |
| moment | 4.11 | 18.74 | 146.32 | 83.74 |
| date-fns | 1.87 | 5.42 | 33.88 | 24.21 |
| d3 | 0.78 | 3.49 | 25.17 | 13.78 |
| three-math | 0.58 | 7.94 | 59.71 | 24.39 |
| mathjs | 3.12 | 12.68 | 112.21 | 59.24 |
| marked | 3.51 | 18.36 | 116.26 | 61.07 |
| highlight | 4.20 | 13.95 | 110.68 | 76.26 |
| preact-dom | 10.61 | 58.97 | 706.63 | 408.56 |
| vue | 13.62 | 72.60 | 794.30 | 413.71 |
| react-client | 5.60 | 56.73 | 569.37 | 331.58 |
| react-ssr | 0.66 | 6.90 | 57.64 | 27.34 |
| data-grid | 4.80 | 19.99 | 155.06 | 159.86 |

Geometric mean, oneecma / other: node 37.31 (27 rows); node-jitless 4.30 (27 rows); jint 0.57 (26 rows);

**Peak resident memory (MB)**

| Workload | node | node-jitless | jint | oneecma |
|---|---:|---:|---:|---:|
| richards | 57 | 48 | 80 | 71 |
| deltablue | 72 | 53 | 114 | 112 |
| crypto | 61 | 47 | 112 | 68 |
| raytrace | 91 | 61 | 115 | 113 |
| earley-boyer | 192 | 178 | 136 | 127 |
| regexp | 93 | 56 | 129 | 124 |
| splay | 361 | 400 | 332 | 499 |
| navier-stokes | 60 | 55 | 117 | 70 |
| pdfjs | 658 | 292 | 217 | 196 |
| mandreel | 117 | 97 | timeout | 294 |
| gameboy | 249 | 153 | 161 | 140 |
| code-load | 609 | 618 | 561 | 220 |
| box2d | 199 | 117 | 126 | 125 |
| zlib | 100 | 100 | 128 | timeout |
| typescript | 499 | 307 | 579 | 455 |
| lodash | 198 | 113 | 152 | 141 |
| moment | 125 | 103 | 127 | 118 |
| date-fns | 123 | 103 | 129 | 133 |
| d3 | 283 | 210 | 142 | 136 |
| three-math | 130 | 182 | 142 | 138 |
| mathjs | 148 | 104 | 165 | 152 |
| marked | 196 | 179 | 162 | 133 |
| highlight | 195 | 181 | 149 | 131 |
| preact-dom | 261 | 187 | 159 | 148 |
| vue | 292 | 234 | 180 | 164 |
| react-client | 200 | 183 | 161 | 133 |
| react-ssr | 189 | 172 | 138 | 125 |
| data-grid | 198 | 183 | 139 | 135 |

Geometric mean, oneecma / other: node 0.83 (27 rows); node-jitless 1.05 (27 rows); jint 0.88 (26 rows);

**Allocated per steady run (MB)**

| Workload | jint | oneecma |
|---|---:|---:|
| richards | 0.05 | 0.01 |
| deltablue | 0.69 | 0.86 |
| crypto | 293.91 | 0.21 |
| raytrace | 46.34 | 74.94 |
| earley-boyer | 179.33 | 40.37 |
| regexp | 62.50 | 131.47 |
| splay | 9.32 | 3.52 |
| navier-stokes | 196.70 | 0.01 |
| pdfjs | 203.91 | 79.50 |
| mandreel | timeout | 0.03 |
| gameboy | 332.73 | 13.81 |
| code-load | 5.01 | 6.35 |
| box2d | 132.45 | 45.07 |
| zlib | 1190.68 | timeout |
| typescript | 614.41 | 427.39 |
| lodash | 33.03 | 21.42 |
| moment | 37.82 | 39.77 |
| date-fns | 14.50 | 28.60 |
| d3 | 7.39 | 7.72 |
| three-math | 24.32 | 7.85 |
| mathjs | 31.77 | 47.32 |
| marked | 132.10 | 123.57 |
| highlight | 78.02 | 158.11 |
| preact-dom | 232.83 | 92.32 |
| vue | 209.92 | 129.49 |
| react-client | 52.87 | 41.58 |
| react-ssr | 12.16 | 7.65 |
| data-grid | 42.37 | 97.89 |

Geometric mean, oneecma / other: jint 0.36 (26 rows);

**Garbage collection pauses in steady state (% of time)**

| Workload | jint | oneecma |
|---|---:|---:|
| richards | 0 | 0 |
| deltablue | 0 | 0 |
| crypto | 1 | 0 |
| raytrace | 0 | 0 |
| earley-boyer | 6 | 3 |
| regexp | 0 | 0 |
| splay | 5 | 10 |
| navier-stokes | 10 | 0 |
| pdfjs | 3 | 2 |
| mandreel | timeout | 0 |
| gameboy | 0 | 0 |
| code-load | 41 | 19 |
| box2d | 8 | 3 |
| zlib | 1 | timeout |
| typescript | 11 | 9 |
| lodash | 4 | 4 |
| moment | 0 | 0 |
| date-fns | 0 | 1 |
| d3 | 1 | 1 |
| three-math | 4 | 1 |
| mathjs | 1 | 5 |
| marked | 8 | 8 |
| highlight | 5 | 6 |
| preact-dom | 17 | 15 |
| vue | 9 | 12 |
| react-client | 7 | 6 |
| react-ssr | 5 | 2 |
| data-grid | 19 | 34 |

Geometric mean, oneecma / other: jint 0.80 (23 rows);

### Where the time goes (indicative)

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
