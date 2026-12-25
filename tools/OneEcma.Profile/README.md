# Why is a script slow

```
tools/profile.sh my-script.js 100        # or a benchmark program: react-ssr, react-client, vue, preact-dom
```

Workloads read their inputs from `~/oneecma/bench-inputs` (`tools/bench-inputs/fetch.sh`; `--inputs DIR` otherwise). The report's line numbers are
lines of the assembled program, whose path the first line gives.

A run is one evaluation of the whole script in a new engine, or with `--call NAME` one call of that function in an engine that
loaded the script once. The report has the first run, then the warm runs after `--warmup` unmeasured ones.

## A program that hosts the engine

The same build watches a program that embeds the engine, without a change to it. Give the program an engine package made with
`-p:OneEcmaProfile=true`, and start it with `DOTNET_STARTUP_HOOKS=<path of oneecma-profile.dll>` and
`ONEECMA_PROFILE_OUT=<directory>`. It needs a build that keeps startup hooks and event sources (trimmed and NativeAOT builds do
not). A report is written there every few seconds and at exit: every engine with its thread and scripts, script functions by
their own time, and the time in host functions apart, by function and by the script function that called it.

## Reading the report

- **Compiled but NOT optimized by .NET** comes first. The engine compiles hot functions to .NET code; .NET leaves a method
  unoptimized when it is past a size limit, which makes a large hot function several times slower than it could be. The report
  gives each limit, the function's size against it, and which it passed. A function too large for one method is compiled as
  several, one for each part of its bytecode: the report gives tier and size for each part, says which parts are not compiled
  yet, and lists the function here when .NET left any part unoptimized.
- **The table** ranks functions by what they cost themselves (`self%`); `total%` includes the functions they call. `how it ran`:
  `compiled`, `interpreted`, `NOT OPTIMIZED`, or a share when a function was partly in each. `interpreted*` has a compiled form
  but spent 10% of its time in it or less; `(?)` means the runtime did not say whether it optimized the method.
- **The details** say why a function ran in the interpreter, what made it leave compiled code, how many calls it got and how many
  frames had to be allocated, which property accesses missed their cache, which built-ins it called and what was allocated.

## How it measures, and what that costs

Another thread looks 20,000 times a second at which function the script is in. On Linux it reads the script thread's
instruction counter (`perf_event_open`; needs `kernel.perf_event_paranoid` of 2 or less, no `perf` program); elsewhere, or with
`--no-counter`, functions are ranked by time. Counts are exact and come from hooks in a build of the engine made with
`OneEcmaProfile=true`, kept apart under `artifacts/profile`. The hooks are conditional methods: any other build has no calls to
them. Results, limits and recordings are the same in both builds. While it counts, the profiler keeps every function it has
counted alive, so the process holds more memory than the script alone would.

A measured run takes about a tenth longer than a run of the normal build.

Samples are statistical: rows under about 1% move from one report to the next. A look that lands during a call may name the
caller. Instruction counts include what the script's thread runs for .NET itself (compiling the engine's methods on first use).
The profiler needs the just-in-time compiler; it says nothing about NativeAOT, where script is always interpreted.
