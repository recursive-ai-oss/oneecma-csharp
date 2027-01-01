# Executor shape: closure tree or bytecode

> **Status.** The engine's executor is a *stack* bytecode machine with an explicit frame stack and the 16-byte `JsValue`
> described here; it was built after this study and replaced the spike, which has been removed. Its speed
> against Jint is measured by `bench/OneEcma.Benchmarks` (`EngineBenchmarks`). The text below is kept for the reasoning behind
> the frame, depth, suspend and tracing decisions, which the engine follows; its timings are those of the study.


Result of a measured spike (a throwaway study project). Two executors were built over the real syntax tree and
benchmarked against each other and against Jint 4.17.0 on the same sources.

## Recommendation

**Register bytecode with an explicit frame stack (shape B).** Speed does not decide it: both shapes are several times
faster than Jint on every script except string building, so the "no worse than about 2x Jint" floor is met with a large
margin (the closure tree is 1.0 to 1.6x faster than bytecode on call-heavy code; bytecode is 10 to 15x faster on
throw/catch). What decides it is the other requirements:

| Requirement | Closure tree (A) | Bytecode (B) |
|---|---|---|
| (a) no unbounded host-stack recursion | Every JavaScript call costs about 1 KB of host stack. Reachable depth was 854 calls on a 1 MB stack, 7,689 on 8 MB, 232,542 on 64 MB. The depth limit is therefore a property of the thread the host happens to call from, which breaks "the limit yields the same diagnostic every time". Deep expression trees recurse the same way and need a guard. | JavaScript calls do not touch the host stack: 400,000 deep on a 1 MB thread (the probe's cap). The limit is a counter and is identical on every host. Only native-to-script re-entry (a `sort` comparator) uses host stack, and that is counted. |
| (b) generators, async, await | No cheap way. Needs a second, resumable form of every node, or a lowering to a flat form, which is a bytecode compiler anyway. | A suspended frame is a copy of its register window plus a pc (see "Suspend"). Natural. |
| (c) fuel | A field decrement on loop back-edges and calls. | The same, in the back-edge jump instructions and in calls. No difference. |
| (d) lean run with spans only, traced replay with the same semantics | Hooks mean a second tree built by a decorating factory, and fused nodes (a register compared with a constant) have no child nodes to hook, so the traced tree must disable the fusions: two code paths that must be kept identical. Frames are pooled, so locals vanish on return. | One dispatch loop generic over a tracer struct. The lean instantiation has empty inlined hooks. The pc maps to a span through a table. Frames and registers are heap data that stay intact until overwritten. |
| (e) no IL, safe code, AOT | Fine. | Fine. The tracer generic is a struct type argument known at compile time, so NativeAOT compiles both instantiations (an AOT check app). |

The cost of choosing B: a compiler with register allocation, jump patching and compile-time environment depth, a
dispatch loop that must be kept correct by tests, and 1.0 to 1.6x slower steady-state calls than a closure tree. Nothing
in the measurements suggests that cost matters for the floor.

A hybrid (tree for plain functions, bytecode for generators) is rejected: it doubles the semantic surface the
conformance suite has to cover.

## What was built

All of it is BCL only, safe code, no IL emission. (The [compiled tier](#compiled-tier) came later and does emit IL, for hot code only.)

- Shared: `JsValue`, shapes and inline caches, arrays with a dense store, ropes for string building, a realm with
  intrinsics (`Math`, `String.fromCharCode`, a few array and string methods, `Error`), and an analysis pass that
  resolves identifiers to bindings, decides which bindings are captured and which can be read before initialisation.
- (A) `Closure/`: each AST node becomes an object with `Eval`/`Exec`. Frames are pooled by call depth. Operator chains of
  more than 32 links evaluate with a loop.
- (B) `Bytecode/`: 16-byte instructions `{op, a, b, c}`, a register machine over one shared register stack, a span table,
  a handler table for `try`, per-site inline caches.
- Subset: numbers, strings, booleans, undefined, null; objects with prototype chains; dense arrays; functions, closures,
  arrows, `this`, `new` on constructor functions; `var`/`let`/`const` with TDZ and per-iteration `let` environments;
  `if`/`for`/`while`/`do`, `break`/`continue` (unlabelled); `throw` and `try`/`catch`. Everything else (classes,
  destructuring, spread, generators, async, `finally`, `switch`, labels, getters/setters, regular expressions, `with`,
  `eval`, `arguments`, template literals, optional chaining, `delete`) throws `SpikeUnsupportedException`.
  Deliberate deviations: top-level `var`/function declarations are locals of the program, not global-object properties;
  sloppy `this` is `undefined`; no Annex B function-in-block var copy; number formatting is approximate.

Tests (48 cases): the benchmark scripts against values computed in C#;
semantics checked on both executors (closure capture per iteration, TDZ, const assignment, error messages with the
callee text taken from the span, evaluation order, `try` through frames); fuel limits on four loop shapes and on
recursion; a 100,000-term sum and a 100,000-link member or call chain on a 256 KB thread; recursion depth on a thin
thread; the traced run.

## Value representation

`readonly struct JsValue { object? Ref; double Num; }`, 16 bytes. A number is `(NumberTag, d)`; undefined is
`Ref == null` so zeroed registers and slot arrays are already correct; null, true, false and the TDZ marker are tag
objects; strings are `string` or `Rope`; objects are `JsObject`. Numbers never allocate. Safe code only, no NaN boxing.

Measured on the same arithmetic loop (5,000,000 iterations, four operations each; BenchmarkDotNet, in-process, one run,
subject to the load noted below, ratios are robust to it):

| representation | mean | vs raw `double` | allocated |
|---|---:|---:|---:|
| raw `double` (floor) | 6.1 ms | 1.0x | 60 B |
| 16-byte struct (reference tag + double), the spike's choice | 44.5 ms | 7.3x | 768 B |
| heap object per number (`sealed class` hierarchy) | 197.9 ms | 32.5x | 480 MB |
| boxed `double` in an `object` slot | 121.4 ms | 19.9x | 480 MB |

The struct is 3 to 4.5 times faster than either heap form and allocates nothing; the heap forms would need a small-integer
cache and escape tricks to approach it, and still allocate for every non-integer result.

Property keys are strings. Objects are a `Shape` (prototype included, so a shape hit implies the prototype) and a slot
array; property sites cache `shape -> slot` for own properties, `shape + holder shape -> slot` one prototype up, and
`shape -> shape` for adding a property. Attributes, accessors, deletion and dictionary mode are not in the spike; they
belong in the shape (flags per key) and in a dictionary-mode fallback.

## Frame and environment layout

- Analysis assigns every binding either a **register** of its function (when no nested function refers to it) or a slot
  in a heap **environment** (`Env { Parent, Slots }`) belonging to its scope. Only scopes with at least one captured
  binding materialise an environment; a closure captures the current `Env` pointer. Variable access is
  `(register)` or `(hops, slot)`, with hops counted at compile time over the scopes that have environments.
- `for (let ...)` with captured bindings copies the environment each iteration before the update expression.
- Bindings that can be read before initialisation (a reference earlier in the text, a reference inside the declarator's
  own initialiser, or any captured `let`/`const`/`class`) are filled with a TDZ marker on scope entry and checked on
  read; all others skip both.
- Bytecode frames: one `JsValue[]` register stack. A call puts the callee, `this` and the arguments in consecutive
  temporaries; the callee's registers start at the first argument, so arguments are passed without copying. Registers
  beyond the arguments are cleared on entry. A `Fr` record (function, pc, base, env, this, return register) is pooled
  per depth and grows on demand. The stack is bounded (64 Mi slots) and checked before growth.

## Fuel, depth and cancellation

- Fuel: `--fuel < 0` on every loop back-edge (the compiler emits distinct back-edge jump instructions, including a
  conditional jump that is always a back-edge) and on every call, script or native. Wall clock and cancellation are
  polled at the same places, every N charges, in the real engine. A `while (!done) {}` shape compiles to a back-edge
  too (tested).
- JS call depth: bytecode compares the frame index with `MaxDepth` at the call instruction. Closure tree: the same
  counter, plus `RuntimeHelpers.TryEnsureSufficientExecutionStack` every 8th call as a host guard, which makes the
  effective limit depend on the host thread.
- Compile-time recursion: the front end bounds nesting (`MaxDepth`, see [ast.md](ast.md)) but accepts 100,000-link flat chains of binary
  operators, member accesses and calls (probe output below). Binary and logical chains are walked iteratively in both
  compilers. Member and call chains are not; every pass has a nesting counter (1,000) and a stack-space check that
  ends in a limit exception, tested at 100,000 links on a 256 KB thread. Without the stack-space check the counter
  alone overflowed at 169 levels in a debug build.
- The interpreter loop and the closure tree both rely on the parser having bounded the rest of the nesting.

## Suspend (generators, async, await)

**Bytecode (designed, not built).** A generator or async function owns a `GeneratorState { BcFunc, pc, JsValue[] saved,
Env, This, state }`. Calling it creates the state and runs nothing (generators) or runs to the first `await` (async).
`yield`/`await` instructions copy the frame's register window (NumRegs slots, typically 10 to 40) into `saved`, store
pc and env, pop the frame and return from the running `Run` invocation with a "suspended" result. `next(v)` pushes a
frame at the stack top, copies `saved` in, writes `v` into the register the yield names and continues at the saved pc.
`throw(e)` and `return(v)` resume at the same pc with a mode flag that a `Resume` instruction after each yield checks:
throw raises at that pc (so the handler table applies), return jumps to the function's cleanup path (finally blocks are
compiled as handlers that rethrow or continue a stored completion). `yield*` and `for await` are loops around the same
instructions. Promise reactions are host jobs that resume the state; an async function awaiting records the awaited
promise in its state, which is what stitches async stacks. Cost: a window copy per suspend and resume.

**Closure tree.** The options, none of them good: (1) a resumable second form of each node keeping its progress in
frame-side state slots and re-walking from the root on resume; roughly doubles the node set and slows both forms;
(2) a thread per generator, which breaks determinism and costs a thread per live generator; (3) lowering generator bodies
to a flat basic-block form, which is a bytecode compiler plus the interpreter for it, i.e. the hybrid.

## Replay and tracing

- Lean run: spans only. Bytecode keeps the pc-to-span table (two ints per instruction); the closure tree keeps start and
  end on each node.
- Traced run (bytecode): `Run<TTrace>` with `TTrace : struct, ITracer`; `OnOp(frame, instruction, pc, stack, sp)` is called
  before every instruction. `NoTrace` is empty and inlined away. `RecordingTrace` acts on the stores only (`InitSlot`,
  `StoreSlot`, `StoreSlotChecked`, `InitGlobalLexical`, `StoreGlobal`, `DefineField`): the compiler keeps a side table
  (`FunctionCode.ValueSpans`, instruction index to the span of the value written) and the tracer records, per binding
  (environment and slot, or global name) and per object-literal property, the span the value was written from; an object
  that is stored again keeps the chain of earlier places (cap 8). The explainer (`Diagnostics/Explain.cs`) reads that
  state and the live environments of the failing frames (captured on `StackFrameInfo` while the error is created) to build
  labels, "did you mean" and locals. It reads data properties only and never runs script.
- The traced run is a replay: the record log supplies clock, randomness and host results, so the same instructions run in
  the same order. Because both instantiations come from one source, they cannot drift apart.
- Closure tree: a decorating node factory for the second tree; fused nodes need to be disabled in it (see the table).

## Host-JIT behaviour worth carrying into the real engine

- The dispatch loop is one very long-running method. Without `MethodImplOptions.AggressiveOptimization` it spends its
  first calls in unoptimised code and on-stack replacement; with it, a single cold run of the bytecode executor dropped
  by 35 to 45% on the scripts tried (fib 76 to 44 ms, loops 92 to 57 ms, informal local timing). It costs
  about 10 ms of JIT up front on a `1 + 1` script. NativeAOT has no such phase. ReadyToRun never precompiles a method
  with that attribute, so the engine holds the loop twice: the build copies it, without the attribute, to
  `RunPrecompiled`, which a process uses when the assembly was compiled ahead of time (see `Interpreter/Vm.cs`).
- The closure tree's many small methods stay in unoptimised code until the runtime's tiering delay passes (100 ms), so
  one-shot scripts shorter than that run unoptimised; marking the loop statements as aggressively optimised did not help.

## Measured

*These tables are from the executor design spike, before 1.0, comparing two prototype executors; they are not release numbers. Measured rows for each release are in [benchmarks.md](benchmarks.md).*

Sources: `SpikeScripts` (fib(25); 1,000x1,000 nested loops; property get/set; closures, `map`/`filter` written in script
and a counter factory; string building with `charCodeAt`; a vector class with `new` and prototype methods; a
recursive-descent calculator over a string; quicksort on 40,000 numbers; 10,000 throw/catch). Each iteration creates a fresh
realm or engine from an already parsed program, so realm set-up, compilation and execution are inside the number.
Ratios are mean time divided by Jint's. Allocation is managed bytes per operation.

### Steady state (BenchmarkDotNet 0.15.8, out-of-process, 3 warm-up and 10 measured iterations)

| script | Jint mean (ms) | Jint alloc | A closure mean (ms) | A alloc | A / Jint | B bytecode mean (ms) | B alloc | B / Jint | B / A |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| startup | 0.001 | 8 KB | 0.002 | 12 KB | 1.43 | 0.002 | 17 KB | 1.83 | 1.28 |
| fib25 | 30.158 | 37 KB | 4.874 | 25 KB | 0.16 | 7.962 | 25 KB | 0.26 | 1.63 |
| loops | 66.312 | 89.4 MB | 12.616 | 19 KB | 0.19 | 18.492 | 24 KB | 0.28 | 1.47 |
| props | 55.497 | 41.7 MB | 16.269 | 24 KB | 0.29 | 22.380 | 34 KB | 0.40 | 1.38 |
| closures | 37.566 | 5.3 MB | 10.509 | 4.8 MB | 0.28 | 15.695 | 4.8 MB | 0.42 | 1.49 |
| strings | 2.941 | 4.5 MB | 2.565 | 3.7 MB | 0.87 | 2.810 | 3.7 MB | 0.96 | 1.10 |
| vectors | 88.959 | 68.2 MB | 15.202 | 24.4 MB | 0.17 | 23.285 | 24.5 MB | 0.26 | 1.53 |
| calc | 112.767 | 6.9 MB | 21.578 | 431 KB | 0.19 | 35.341 | 446 KB | 0.31 | 1.64 |
| qsort | 107.468 | 27.9 MB | 22.868 | 2.0 MB | 0.21 | 23.728 | 2.0 MB | 0.22 | 1.04 |
| throws | 31.840 | 14.3 MB | 17.621 | 6.0 MB | 0.55 | 1.400 | 1.3 MB | 0.04 | 0.08 |

The `startup` row (`1 + 1`) is realm construction: 2 microseconds for both executors, against Jint's 1.

An earlier run of the same harness (before the dispatch loop was marked aggressively optimised and the frame pools
became lazy) gave ratios to Jint within 0.1 of these on every script (closure tree 0.15 to 0.97, bytecode 0.21 to 1.01,
except `throws` 0.52 and 0.04 and `startup`), so the conclusions do not depend on the noise below.

### Cold, one script per fresh process (parse included, median of 5, ms and peak resident set in MB)

| script | Jint ms | Jint peak RSS MB | A ms | A RSS MB | B ms | B RSS MB |
|---|---:|---:|---:|---:|---:|---:|
| startup | 64 | 47 | 15 | 33 | 28 | 40 |
| fib25 | 255 | 50 | 59 | 36 | 44 | 43 |
| loops | 441 | 98 | 173 | 36 | 57 | 43 |
| props | 324 | 95 | 126 | 37 | 90 | 43 |
| closures | 318 | 56 | 105 | 42 | 63 | 48 |
| strings | 117 | 55 | 40 | 40 | 47 | 46 |
| vectors | 415 | 98 | 118 | 61 | 78 | 67 |
| calc | 449 | 60 | 190 | 38 | 119 | 43 |
| qsort | 425 | 80 | 169 | 38 | 82 | 45 |
| throws | 195 | 72 | 76 | 51 | 44 | 44 |

A fresh process pays JIT time: the closure tree runs most of a short script in unoptimised code, the bytecode loop (marked
aggressively optimised) pays about 10 ms up front and then runs optimised. Under NativeAOT there is no such phase.

### Reachable call depth (host thread stack, `MaxDepth` raised to 1,000,000)

| host stack | closure tree | bytecode |
|---|---:|---:|
| 1 MB | 854 | 400,000 (probe cap) |
| 8 MB | 7,689 | 400,000 (probe cap) |
| 64 MB | 232,542 | 400,000 (probe cap) |

Front-end acceptance of 100,000-link chains on a 256 KB thread: binary operators, member accesses and calls parse; a chain of
100,000 nested assignments stops with the parser's own nesting limit.

### Method and caveats

- Machine: AMD Ryzen 9 7950X3D, 16 cores / 32 threads, Linux x86-64, .NET SDK 10.0.402, runtime 10.0.13, BenchmarkDotNet
  0.15.8, Jint 4.17.0, Release builds with default tiering and dynamic PGO. The runs were serial and single-threaded.
- Load: the machine was shared and other jobs ran during every run (load average between 4 and 14 on 32 threads), so
  these numbers are indicative, not publishable; repeat on an idle machine before quoting absolute times. Reproduce with
  `bench/OneEcma.Benchmarks` (`--filter '*ExecutorBenchmarks*' '*ValueRepBenchmarks*'`, then `cold <jint|closure|bytecode> <script>`
  five times per pair).
- Within-run noise is visible in the differences between the two runs (up to 25% on one executor for a script); the
  Jint column moved by a similar amount, which is why only ratios are used for conclusions.
- The closure tree has pooled frames, fused register/constant nodes and inline caches; the bytecode has inline caches,
  fused compare-and-jump and window-passed arguments. Neither is tuned to the end.


## Call frames and scope environments are reused

The engine (not the study above) reuses the objects a call allocates, because a recursive kernel otherwise allocates
about 500 bytes per call (a `Frame`, its stack array, the scope `Env` and its slot array).

- **Frames.** When a function returns normally, `Op.Return` hands the finished `Frame` to `Frame.Recycle`, which puts it on a
  free list kept on its `FunctionCode` (up to 64 per function, so recursion to that depth allocates nothing). `PrepareFrame`
  takes from that list through `Frame.Obtain`. The stack array is cleared on release, so a reused frame starts with every
  local `undefined` exactly like a new one.
- **Environments.** `PushScope` takes an `Env` from a free list on its `ScopeInfo` (`Env.Obtain`); on return, `Env.Release`
  puts back the environments the call created, from the innermost outwards, stopping at the first one that was captured.
  `PopScope` gives the scope of a block back as soon as the block is left, unless it was captured (`Env.Leave`): a handler
  holds only the chain at its `try`, a suspended call only its current chain, and a mapped `arguments` object the function's
  own scope. Compiled code does the same. A traced run gives back nothing.
- **Calls in place.** A function expression called where it stands (`function (a) { ... }(x)`) inside a function, which names no binding of
  that function and has no function, class, private name or direct `eval` inside, captures the environment the outer
  function itself closed over, so the outer call's environments are not held and are reused. A function around it with a
  direct `eval` or a `with` turns this off. A strict one also has one function object for all calls in the same
  environment and realm, held weakly: nothing can reach it (no `arguments.callee`, never anyone's `caller`, no name of
  its own to say). Each call is billed as a new object would be. A report still lists and suggests the outer function's
  bindings, taken from the calling frame.
- **What is never reused.**
  - module frames, and generator and async frames that have not completed (see below);
  - the entry frames of scripts and eval (a function called from native code is reused once it returns);
  - eval frames, which run in their caller's environment and so do not own it;
  - an `Env` whose `Captured` flag is set: the constructor of `ScriptFunction` and the creation of a mapped `arguments` object
    mark the environment and every ancestor. Holding an environment holds its parents, so the invariant is "an ancestor of a
    captured environment is captured".
  - frames that leave by an exception, and the frame of a tail call (its arguments still sit in the old frame's stack): they are
    simply left to the collector.

- **Generators and async functions.** Their frames and environments go back to the same lists once the call has completed:
  when a generator returns (its object then lets go of the frame), and when an async function returns or, after an `await`,
  ends either way. Nothing else may refer to the frame by then: a promise forgets the frame that awaits it when it settles.
  Each activation is billed as if its frame and environments were new, so a replay, which reuses nothing, reaches the same
  limits. A list slot is emptied when such a frame or environment is taken from it, because the call may be suspended and
  then dropped, and a suspended frame forgets its callers.
- **Arrow functions do not hold frames.** A call reads `this`, `new.target` and the function `super` belongs to through its
  `ThisContext`, which is the frame itself. When an arrow that uses one of them (or contains a direct `eval`) is created, or
  `eval` code is run, the three values move to a small object that the call, the arrow and the eval code share, so a later
  `super()` in any of them is seen by all (ECMA-262 9.1.1.3, BindThisValue). Other arrows keep nothing of the call but their
  scope.
- **Traced runs** (`RecordingTrace`) never recycle, because the explainer keeps environments and frames alive for the report.
- Anything new that stores a `Frame` or an `Env` beyond the call must call `MarkCaptured`, or for a
  generator or async frame let go of it before the call completes.

## The arguments object is made on demand

In fast mode a function gets a marker instead of the object. `arguments.length`, `arguments[x]` and a call named `apply` that
passes `arguments` as its second argument answer from the frame (a mapped element from the parameter's environment slot),
and `Function.prototype.apply` takes the list from the calling frame. Any other read of `arguments` makes the object then,
once per call, and so does a key that is not an index in range or an `apply` that is not the built-in. A binding that has
been assigned another value, by an assignment or by a block function named `arguments`, is read as that value. Entry bills
the allocation budget what making the object would, so both modes stop at the same limit. A mapped object holds the
parameters' environment, which is billed on entry too but marked captured only when the object is made, so a call that makes
none returns it to the free list. Functions with direct eval,
`with`, non-simple parameters, arrows that mention `arguments`, generators and async functions always make it.

A frame's argument values are a region of its caller's stack, which therefore has to stay untouched while the callee runs.

Measured effect on `fib(25)` (about 243,000 calls): allocation 139 MB to 0.3 MB per run (what remains is realm setup), and 42 ms to 27 ms.

BenchmarkDotNet 0.15.8, .NET 10.0.13, Jint 4.17.0, AMD Ryzen 9 7950X3D (16 cores, 32 threads), machine
load average 4 to 12 from other jobs (so the times are indicative; the closures, loops and qsort rows were run again, twice each
way, to get past noise). Each run builds a fresh engine, so setup, parse and compile are inside the number. "Before" is the
same bench project on the commit before this change.

| row | before ms | before alloc | after ms | after alloc | Jint ms | Jint alloc |
|---|---:|---:|---:|---:|---:|---:|
| fib25 | 42.1 | 139,216 KB | 27.5 | 307 KB | 31.4 to 38.2 | 42 KB |
| loops | 93.8 (re-run 87.2, 85.2) | 757 KB | 85.8 (re-run 87.2, 107.8 noisy) | 298 KB | 63.8 to 68.9 | 91,551 KB |
| props | 57.6 | 768 KB | 58.6 | 308 KB | 57.6 to 60.3 | 42,752 KB |
| closures | 91.9 (re-run 92.1, 97.3) | 153,546 KB | 111.9 noisy (re-run 78.2, 76.5) | 5,310 KB | 39.9 | 5,412 KB |
| strings | 6.41 | 4,504 KB | 6.15 | 4,044 KB | 3.14 | 4,568 KB |
| vectors | 102.6 | 247,661 KB | 65.2 | 28,452 KB | 91.9 to 100.4 | 69,873 KB |
| calc | 128.8 | 312,418 KB | 88.6 | 800 KB | 117.9 to 120.2 | 7,120 KB |
| qsort | 93.6 (re-run 105.0, 94.9) | 23,159 KB | 122.1 noisy (re-run 93.2, 92.1) | 2,396 KB | 117 to 152 | 28,579 KB |
| throws | 12.3 | 28,894 KB | 9.8 | 23,357 KB | 33.9 to 36.3 | 14,630 KB |
| startup | 0.315 | 742 KB | 0.116 | 282 KB | 0.002 | 10 KB |

No row is slower beyond its measured error; the rows that look slower in one run (closures, qsort, loops) have error bars of
20 to 50 ms there and are faster or equal when repeated.

## Strings, closures and one-step loop sequences

The `strings` and `closures` kernels sat at about 2x Jint after frame reuse. What cost the time, in the order it was found:

- **`Array.prototype.push` listed the keys of every prototype on each call.** The dense fast path asks whether an index key anywhere on
  the prototype chain could intercept the new element; it answered by collecting the keys of `Array.prototype` and
  `Object.prototype` (about 60) per push. `Shape.DigitKeys` now counts keys that start with a digit, kept up to date as keys are
  added and removed, so the answer is a field read per prototype. 300,000 pushes: 101 ms to 37 ms.
- **Function objects built their `prototype` object eagerly.** It is now created on first use (see "Deferred own properties" in
  `runtime.md`); a closure that is only called costs a function object and an exactly sized three-slot array. Creating 300,000 closures:
  57 ms to 42 ms. Built-in functions also get exactly sized slot arrays (realm creation allocates 15 KB less).
- **Rope flattening** fills the result from the end and follows the left spine without a stack; `String.prototype` method lookups on a
  string primitive are cached per site, and `length` does not flatten a rope; `string + number` skips `ToPrimitive`.
- **Loop sequences.** Variables live in scope environments, so a counting loop spent most of its time in `LoadSlot`/`PushInt`/`Lt`/
  `JmpIfFalse`-style instruction chains. The compiler marks the first instruction of three sequences (`Instr.Fused`): a slot compared
  with an integer constant and a branch, `a++` as a statement, and `a += n` as a statement. The untraced dispatch loop runs a marked
  sequence in one step when the slot holds a number and otherwise executes the instructions one by one; the instructions after the
  first are unchanged and remain jump targets, so positions, handlers and behaviour are the same and a traced run never looks at the
  mark. An empty 1,000,000-iteration loop: 50 ms to 13 ms.

One defect turned up by the replay fuzzer is fixed in `Agent`: describing a memory limit lists frame locals, previewing a rope local
flattens it, and flattening is charged to the budget that had just run out, which raised the limit again inside its own description
until the host stack was gone. Charges made while a limit is being described are recorded but do not raise.

Measured in one locked job on the benchmark machine (AMD Ryzen 9 7950X3D, 32 threads; load average 8 to 11 from other projects'
unlocked jobs before, during and after; .NET 10.0.402, Jint 4.17.0, BenchmarkDotNet 0.15.8, same bench project and command for
both trees). Each tree ran twice, interleaved; the "before" tree is the commit before this change. Times are means in ms, and
the two runs of a tree agreed within 3% except where noted.

| row | before ms | after ms | Jint ms | after / Jint | alloc before to after, KB |
|---|---:|---:|---:|---:|---|
| fib25 | 28.6 | 24.7 | 33.7 | 0.73 | 313 to 297 |
| loops | 85.1 | 53.7 | 65.8 | 0.82 | 303 to 287 |
| props | 59.1 | 49.0 | 58.9 | 0.83 | 313 to 298 |
| closures | 80.2 | 42.5 | 40.5 | 1.05 | 5,315 to 5,268 |
| strings | 6.78 | 3.81 | 3.24 | 1.18 | 4,050 to 3,010 |
| vectors | 67.1 | 63.4 | 94.8 | 0.67 | 28,457 to 28,442 |
| calc | 88.7 | 84.5 | 120.1 | 0.70 | 806 to 790 |
| qsort | 94.5 | 79.2 | 114.2 | 0.69 | 2,402 to 2,387 |
| throws | 10.8 | 9.4 | 34.4 | 0.27 | 23,362 to 23,347 |
| startup (realm) | 0.111 | 0.107 | 0.002 | 60 | 287 to 272 |

No row is slower. Startup time is unchanged within noise; only its allocation moved. An earlier locked run of the tree before
the loop-sequence change gave closures 48.5 and 50.5 ms and strings 5.3 ms, so the first three changes account for most of the
closures row and the loop sequences for most of the strings row.

## Two execution tiers (`ExecutionMode`)

`ScriptEngineOptions.Mode` is `Fast` (the default) or `Friendly`. Both run the same bytecode VM and have the same semantics, limits, recording and cancellation; they differ in how much bookkeeping the run keeps for explanations.

- **Fast.** Bindings that nothing can capture (no closure, class or direct `eval` inside the scope, no `with`, not a module, global, class or eval scope, no mapped `arguments`, no `using` declaration in the scope) live in frame slots instead of an environment. This includes the parameter scope and the body scope of a function with default values. Let/const temporal-dead-zone checks are compiled in only where an access can precede the initialisation. A few short number sequences (compare a local with an integer constant and branch, `a++`, `a += n`) compile to one fused instruction that tests its operand types and otherwise does exactly what the first unfused instruction did; the instructions after it stay in place, so positions and jump targets are the unfused ones.
- **Array literals that only a pattern sees.** In `[a, b] = [c, d]` with its value unused, or `let [a, b] = [c, d]`, with up to four elements and no hole or spread, the realm keeps one array per length and one array iterator and uses them again, so nothing is made. This applies while `Array.prototype[Symbol.iterator]` and `%ArrayIteratorPrototype%.next` are the original ones, and the two objects are kept only if no `return` method can be found on the iterator when the pattern ends; otherwise the ordinary algorithm runs. Bytes billed and built-in calls counted are those of the ordinary path.
- **Array literals of constants.** A literal whose elements are all numbers, strings, `true`, `false`, `null`, `!0`, `-1`, `void 0` and the like, with no hole or spread, is one instruction. The arrays it makes read one store kept with the code and copy it before their first write; only the array class can reach a store to write it. Bytes billed are those of an array with its own store.
- **Friendly.** Every scope has an environment, no fusion. This is what the explaining replay always runs in.
- **Reports.** An error that reaches a report is explained by replaying the record log in friendly mode (provenance, locals, did-you-mean), so a fast run's report is byte-identical to a friendly run's. The scripts in the execution-mode test render in both modes, including JSON, and compare.
- **Charging.** Environments are billed when first held (see `runtime.md`), which does not depend on whether an environment was materialised, so both modes hit a limit at the same step.

### Block and `for` scopes in script code

A nested block or `for` scope in script (global) code is treated like one in a function: with nothing inside that can capture it, its bindings are frame slots, and the fused loop steps apply. Only the script's own top-level `let`, `const` and `class` declarations are environment-record bindings, because later scripts must see them. A script-level `{ let n = 0; for (let i = 0; i < N; i++) { n += x.y; } n }` and the same text inside a function run in the same time (1,000,000 iterations, same session: 70 ms and 74 ms).

### Global reads

A read of a global name (`Math`, a top-level `var` or function, a host-defined global) used to ask the global lexical table and then hash the name in the global object's shape on every execution. Each read site now remembers the global object, its shape and shape version, the slot, and how many global lexical bindings existed. While all four are unchanged the read is one slot load, or for an accessor (a Window's attribute) one slot load and the call of the getter. Any added, removed or reconfigured property (an ordinary shape is replaced; a dictionary shape bumps its version), a new global `let`/`const`/`class` that could shadow the name, or another realm's global object makes the site take the full lookup and fill again. A global object that overrides reads is never cached. Each write site remembers the same things (or the lexical cell) once it has written the general way: it writes the slot directly while the property is a writable data property and nothing has to be asked about writes to the global object (no guard, no exotic `[[Set]]`). A loop that only reads a global dropped from 52 ms to 34 ms per million reads, and `Math.abs(3)` in a loop from 7.4 to 6.4 ms per 100,000 calls.

### The dispatch loop must stay small enough to compile well

`Vm.Run` is one method with a `switch` over every opcode. The .NET JIT gives up on a method with too many locals: it stops tracking variables for the register allocator (past 1,024 locals, so the program counter, stack pointer and code array of the loop lived in memory, and every dispatch loaded and stored them) and it stops inlining (so `JsValue.IsNumber` and `FromNumber` became real calls). A profile of the compiled loop, with samples attributed to instructions, showed this directly: 25 memory operations around each dispatch. Raising the tracking limit with an environment variable made a loop of calls and property reads 28% faster, which confirmed the cause; a library cannot set that variable, so the loop was made smaller instead.

The rules the code now follows:

- `Run` keeps the opcodes that are common in hot code or that change the running frame (calls, returns, construction, generators, await): locals and slots, arithmetic and comparison, jumps, property access, calls.
- Every other opcode lives in `RunCold` (`VmCold.cs`), a separate method that receives the dispatch loop's registers (frame, stack, function code, stack pointer, program counter) and returns the new stack pointer and program counter. It never changes the running frame. An opcode moves only when its body has no `return`, `goto`, `continue` or frame assignment, so the move is mechanical; a cold call costs a few nanoseconds, small beside what those opcodes do.
- New opcodes go to `RunCold` unless they are hot or change the frame. Before adding to `Run`, check the speed of the loop in the benchmark project (`cmp`, `platform-min`): a few hundred bytes of IL decide whether the loop compiles to registers.
- The dispatch registers are never passed by `ref` (that would put them in memory); calls that update them use copies.

Effect, same machine and session, against the build before the change (fastest of 25 fresh-engine runs, ours over Jint, indicative): fib25 0.60 to 0.47, loops 0.76 to 0.62, props 0.85 to 0.64, closures 0.92 to 0.68, strings 1.02 to 0.76, vectors 0.52 to 0.44, calc 0.49 to 0.39, qsort 0.54 to 0.40, lodash 0.55 to 0.45; platform method 1.07 to 0.75, indexed 0.57 to 0.46.

### Native calls

A call from script into a built-in no longer saves and restores the previous "current native" record when none is set (the usual case): it stores the three fields and puts constants back. The call opcode tests for a native function before the general callable path. An integer-valued number converts to text without the general shortest-digits routine.

## Realm creation

A new realm defines roughly 1,500 built-in functions. Two costs dominated it and are fixed in `Shape`:

- A shape with more than 8 keys built a key index (a dictionary) the first time it was looked up. Defining a built-in
  prototype adds keys one at a time and checks each shape once, so every intermediate shape built an index (quadratic work and
  allocation). A large shape now walks its key chain for its first four lookups and builds the index only when it is looked up
  repeatedly.
- Every shape allocated a transition dictionary for its successors. Most shapes have exactly one, so the first successor is kept in a
  field and the dictionary is created for a second.

Realm creation went from about 210 us and 737 KB to about 84 us and 276 KB (timing loop of 2,000 engines in one process). Making
intrinsics lazy was considered and not done: the remaining cost is spread over all areas, and a lazy global would need a check on
every global and slot read to stay unobservable.

## Long-lived process

`dotnet run -c Release --project bench/OneEcma.Benchmarks -- longrun [rounds]` runs every kernel in sequence in one process, with a
fresh engine per run and then with one engine reused, and prints a column per kernel per round. Run in this form, in forward
and reverse kernel order, with tiered PGO on and off, and with each kernel alone, times were flat after the first (JIT) round and
equal to the isolated runs, so there is no slowdown that grows with process age. A 24-round run on the benchmark machine stayed
within about 4% from round 1 to round 23 for every kernel, with a Jint control column in the same process that moved with the
machine (a short step of 10 to 15% in all columns during an earlier run coincided with other jobs on the machine). The commit
before this change behaved the same way when run in these forms, and so did the earlier engine core, so an earlier report of
later kernels being slower in one process was a measurement artefact. The record log is bounded (8 MiB), and a reused
engine's log grew by 3 to 26 KB per kernel run with no change in time.

## Parse and compile allocation

A small script spends more memory getting ready to run than running, so the front end keeps its working storage small and reused.

- **Compile containers are reused.** The per-function emission state (instruction list, span records, constants, names, nested
  function and scope lists, control stack) is recycled through a small per-thread pool when a function finishes: a script of
  many functions allocates containers for its deepest nesting once, and the next compile on the thread starts with them. Buffers
  that grew large (over 8,192 instructions, 2,048 constants or names) or a pool deeper than 8 are dropped. Compiling never runs
  script, so one pool per thread is safe. The three per-instruction span arrays of a finished function are still exact-size.
- **Value spans** (where a stored value was written, for provenance) are a sorted array searched by instruction index, not a
  dictionary.
- **Parser tables are made on first use** (error positions, trailing-comma spreads, export names,
  labels); a script without errors makes none of them. The records the cover grammar needs per assignment expression come from a
  free list.
- **The lexer shares names and avoids substrings.** Reserved words are looked up on the source slice and use the table's own
  string; other names go through a direct-mapped cache keyed by the slice, so a name repeated in a script is one string; a
  template part with no escape or carriage return is one substring for both cooked and raw text; a decimal integer of up to 15
  digits is computed without parsing text.
- **Compiler loops over AST lists use a struct enumerator** instead of the boxed interface enumerator.
- Per-engine fixed cost: the engine makes no dictionary, set or weak table until a feature that needs one is used (platform
  interfaces, host types, replay bookkeeping, stack-map cache).

The `ParseCompileBenchmarks` rows and `OneEcma.Benchmarks alloc` report bytes for parse and for parse plus compile per source
row. Measured with the same script before and after (warm process, bytes per call): the 402-character mixed script went from
17,240 to 14,648 for parse and from 56,864 to 30,136 for parse plus compile; the 14 KB minified bundle from 1,525,744 to 904,464
bytes; the one-line script `1 + 1;` from 3,904 to 2,296 bytes.

## Function bodies wait for their first call

Most functions of a large script are never called, so the engine does nothing for them that can wait.

- **Parsing is complete.** Every body is parsed and checked before anything runs, so syntax and early errors are reported as the
  specification requires (ECMA-262 17). In sources of 512K characters or more, and in everything an engine parses once it has parsed that much, the
  engine's parse then drops the body: the tree keeps the function's place,
  parameters and flags, and what the parser knew there. Text given to `eval` and the `Function` constructors is read the same
  way, and counts towards the engine's total. Bodies under 64 characters, those that hold a direct `eval` or `with`, or belong to a
  function with default or destructuring parameters are kept, as is a function written after `!` or a grouping `(`, which is
  usually a wrapper called at once, and a function passed to a call (written after `(` or `,`) that holds 64K characters or more
  outside the bodies dropped from it, as module loaders are given: parsing that much twice costs more than holding its tree.
- **A body kept at parse time is dropped later if nothing has called the function.** In a smaller script or module, what runs at
  once is read only once; when the entry that read the source ends (the outermost one, when it throws or meets a limit too),
  the engine takes the body out of the tree of every function it has not compiled. A function is dropped at most once, so it
  is parsed twice at most. The same applies to a wrapper that a larger script keeps. The rules above about which bodies can be
  left out hold here too. Code from `eval` and the `Function` constructors, prepared sources and built trees are not touched.
- **A dropped body costs little to check.** The parser keeps the nodes, scopes and bindings it made for the body and uses the
  same objects for what it reads next, so reading a script allocates about what its kept tree and its largest dropped body need.
  A parse that keeps every body (`JsParser.Parse`) makes each node once.
- **The first call parses the body again and compiles it.** Nothing else of the script is read. Bodies of the functions inside
  are dropped again.
- **Evaluations of a prepared source share bytecode.** From the second on, a function is compiled into a template that is never run;
  every evaluation runs a copy of it, which shares the arrays nothing writes to (instructions, positions, constants, declaration lists)
  and has its own property caches, scopes, frame and environment pools, template sites, constant arrays, counters and compiled forms.
  The copy behaves as a fresh compile would, and nothing of it is billed, as bytecode never is.
- **Bytecode is made at the first call** for every function, from built syntax trees too, and each property cache when its
  instruction first runs. The settings that shape it (execution
  mode, proper tail calls) are the ones in force when the script was compiled.
- Neither step is billed as fuel or memory, so limits are met at the same instruction in a run and in its replay.

`OneEcma.Benchmarks load <file>...` reports lexing, parsing and compiling time and allocation, and the memory held afterwards,
per million source characters.

## Open points for the engine core

- Native-to-script re-entry (`Array.prototype.sort` calling a script comparator, `Proxy` traps, getters) re-enters `Run`
  with a counter; the real core needs a cap on that nesting and a decision for what a generator does when resumed inside
  a re-entry.
- Member and call chains of 100,000 links are accepted by the parser; the bytecode compiler can walk them with a loop
  (not done in the spike), the closure compiler cannot without flattening.
- `JsValue` at 16 bytes costs write barriers on every register store; a split register file (numbers in a `double[]`,
  references in an `object[]`) is a possible later optimisation that needs the benchmark to justify it.
- Superinstructions and cached-global shortcuts were only done for compare-and-jump; the call path (callee lookup through
  an environment slot, window clearing) is where bytecode loses to the tree and is the first place to tune.

## Compiled tier

In fast mode, a function that has been called, or has looped, often enough (3,000 times) is translated from its bytecode to IL
(`DynamicMethod`). The interpreter stays the reference: it runs cold code, every traced replay, and everything under NativeAOT,
where there is no dynamic code. `ScriptEngineOptions.CompileHotCode = false` turns the tier off.

- **The compile threshold.** An application can change the 3,000, to weigh compiling code that may not run much longer against
  interpreting it, with the `AppContext` value `RecursiveAI.OneEcma.CompileThreshold`: a whole number from 100 to 1,000,000, read
  when an engine is made. Anything else means 3,000. In `runtimeconfig.json`:
  `"configProperties": { "RecursiveAI.OneEcma.CompileThreshold": 10000 }`. The count after which further forms are made (below)
  is a multiple of this threshold, so it moves with it. It changes no result and no limit, and does nothing where the compiled
  tier is off.

- **Compiled code is taken up early.** A function that has run 16 times looks whether the same bytecode has been compiled already,
  by another engine or an earlier evaluation in the same one, and then uses that at once: a script loaded again does not run its first
  3,000 calls of every hot function interpreted. Where the compiled form guesses at built-ins, the function that takes it up has
  nothing to guess with and calls the general way; no second version is compiled for it.
- **Same bytecode, same positions.** Compiled code works on the same frames. At any instruction it can write its locals and operand
  stack into the frame, store the position and return to the interpreter, which carries on there. Instructions it does not implement
  therefore need no second implementation.
- **Taking over a running frame.** Compiled code is entered at the start of a function, at a loop header and at the instruction after a
  call, so a loop that becomes hot while its function runs, or a caller whose callee had to be interpreted, gets back to compiled code.
- **Leaving at any instruction.** A frameless activation that leaves gets its frame from its activation record, and its
  callers get theirs as for a short host stack. An activation that is compiled into its caller keeps the same record, and
  takes the step, the depth and the frame's bill that a call takes, so stack traces and limits are those of a call; leaving
  makes its frame on the caller's. Tests translate every instruction with a forced way out that is taken now and then.
- **Numbers.** Locals and operands that are numbers on every path are kept unboxed. Other values are tested where they are used.
- **Calls.** A compiled function calls a compiled function directly, with the same frames as the interpreter. When the callee is not
  compiled, or the host stack runs low, every compiled caller returns to the interpreter, so script call depth stays a counter that
  does not depend on the thread's stack size.
- **Calls without a frame.** A function that uses nothing a frame is needed for is translated a second time, to a method that takes
  `this` and up to 12 parameters as .NET arguments and keeps its scope in a local (`Jit/Frameless.cs`). `try` is a .NET exception
  block there. A function with a rest parameter takes its arguments as a span. Iterators (`for-of`, array patterns, spread) work on values
  the method holds, so they need no frame either. Functions that make an `arguments` object, or use `super` or private names, keep it. A compiled
  caller calls such a callee directly, with no `Frame` and nothing written to a stack array; a built-in that calls back does the
  same. What a stack trace, `f.caller`, a throw site and a limit report need of the call is one record per call depth
  (`Agent.Acts`), and a frame knows its depth, so a walk finds the frameless calls between two frames. Steps, the depth limit and
  billed memory are those of a call with a frame: `FunctionCode.Bank` counts the frames the free list would hold. When the host
  stack runs short the callee and each frameless caller get their frames and the interpreter carries on, as for compiled code
  with frames. A function that script throws pass through often (200 times) gets its frames back, because a throw through
  frameless code is a .NET exception. A record lets go of its function and receiver when the step counter is next refilled
  and when the outermost call returns.
- **When the further forms are made.** The method without a frame, and the one that calls such methods directly, are asked for
  after compiled code has gone on being called 3 times the compile threshold (9,000 times). An application can change the factor,
  to weigh more compiling in a first run against earlier calls without frames, with the `AppContext` value
  `RecursiveAI.OneEcma.FurtherFormsFactor`: a whole number from 1 to 100, read when an engine is made. Anything else means 3.
  In `runtimeconfig.json`: `"configProperties": { "RecursiveAI.OneEcma.FurtherFormsFactor": 1 }`. It changes no result and no
  limit, and does nothing where the compiled tier is off.
- **Calls from native code.** A callback, getter or other function called by a built-in or by .NET that is already compiled is
  entered directly, without the interpreter loop, which clears a large stack frame on each entry. The loop takes over if the
  function leaves compiled code or throws.
- **Limits.** Fuel is charged at the same calls and back-edges and memory at the same allocations as in the interpreter, so a limit
  stops a script at the same instruction in either tier and in a replay.
- **Compiling** happens on a pool thread while the interpreter carries on; a change of tier is not observable. Compiled methods are
  shared by engines that run identical bytecode.
- **Exceptions.** `try` keeps the handler list the interpreter keeps. Locals a handler reads are written through to the frame. A
  throw that a compiled callee catches is caught at the call into that callee, so its callers keep what they hold.
- **Not compiled:** generators, async functions, modules, eval code, direct `eval`, `with`, `using` declarations,
  class definitions and very large functions.
- The IL is verifiable: no pointers, no by-reference arithmetic, every array access is bounds checked.

