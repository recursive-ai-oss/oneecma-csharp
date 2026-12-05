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

Machine: AMD Ryzen 9 7950X3D (16 cores, 32 threads), Linux x64, .NET SDK 10.0.402 / runtime 10.0.13, Node v24.22.1.

## Results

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

## Platform objects against Jint's CLR interop (indicative)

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
