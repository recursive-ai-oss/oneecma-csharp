# Host API (low level)

The host API is the base layer: `[JsExport]` bindings, the JSON-Schema tool helper and `ScriptEngine.Evaluate` are all written
with only the public types below, so a host can build its own happy path the same way. Nothing here uses reflection or emits code;
it is safe under NativeAOT and trimming.

All calls run on the thread that owns the `ScriptEngine` (an engine is not thread-safe). A host callback runs on that thread; a task
returned by a host method resumes script on that thread when the engine is pumped (see "Tasks").

## Types

| Type | Role |
|---|---|
| `ScriptEngine` | One agent: realm, job queue, limits. `Evaluate`, `EvaluateAsync`, `EvaluateAsyncBody`, `CheckAsyncBody`, `CheckAndRepairAsyncBody`, `EvaluateModule`, `RunJobs`, `RunUntilIdle(Async)`, `Await(Async)`, `Call`, `GetProperty`, `SetProperty`, `DefineGlobalFunction`, `CreateRealm`, `MainRealm`, `Install`. |
| `JsRealm` | A global object with its own built-ins. Creates and inspects values, defines properties, calls functions, makes promises, wraps .NET objects. `engine.MainRealm`, `engine.CreateRealm()`. |
| `JsValue` | 16-byte struct: undefined, null, boolean, number, string, symbol, BigInt, object. `FromNumber/FromString/FromBoolean/FromBigInt/FromObject/FromSymbol`, `IsX` tests, `AsNumber/AsString/AsBoolean/AsBigInt/AsSymbol/AsObject`. |
| `JsObject` | Any object, opaque; use `JsRealm` to read and write it. `JsHostObject` is the object that stands for a .NET object (`Target`). |
| `JsAttributes` | `Writable`, `Enumerable`, `Configurable`, `All`, `Method` (writable and configurable, hidden: the default for host members). |
| `JsPromise` | A promise made in C#: `Value`, `State`, `Result`, `Resolve`, `Reject`, `OnSettled`. |
| `HostFunction` / `HostConstructor` | Delegates for host functions `(this, args) -> value` and constructors `(args, newTarget) -> value`. |
| `JsException` | A thrown script value. `new JsException(value)` throws a script value from a host function; `Report` is the `Diagnostic`; `InnerException` is the original .NET exception when the error came from one. |
| `JsLimitException` | A limit (fuel, memory, wall clock, native re-entry depth) ended the run; `Report` is the `Diagnostic`. Call depth and string length are a catchable `RangeError` instead, and cancellation throws `OperationCanceledException`. |
| `IJsHost` | Clock, randomness, locale, modules, printing: everything environmental. `DefaultHost` is the system implementation; `InMemoryModuleHost` serves modules from strings. |

## Values, properties and functions

```csharp
var engine = new ScriptEngine();
JsRealm realm = engine.MainRealm;

JsObject cart = realm.NewObject();
realm.DefineData(cart, "total", JsValue.FromNumber(12.5));                         // enumerable, writable, configurable
realm.DefineData(cart, "id", JsValue.FromString("c1"), JsAttributes.Enumerable);   // read-only
realm.DefineAccessor(cart, "double",
    realm.NewFunction("get double", 0, (_, _) => JsValue.FromNumber(realm.ToNumber(realm.Get(cart, "total")) * 2)),
    setter: null, JsAttributes.Enumerable);
realm.DefineData(realm.Global, "cart", JsValue.FromObject(cart));

JsObject items = realm.NewArray([JsValue.FromString("pen"), JsValue.FromNumber(3)]);
foreach (JsValue key in realm.OwnKeys(cart))                  // spec order: integer keys, strings, then symbols if asked
    Console.WriteLine(realm.ToDisplayString(key));

JsObject math = realm.Get(realm.Global, "Math").AsObject!;
JsValue max = realm.Call(realm.Get(math, "max"), JsValue.Undefined, JsValue.FromNumber(1), JsValue.FromNumber(9));
```

- `NewFunction(name, length, fn)` makes a function; a .NET exception thrown inside it reaches script as an `Error` (below), except an `OutOfMemoryException`, which ends the run with `LimitKind.Memory`.
- `NewConstructor(name, length, construct, out prototype, basePrototype)` makes a class: calling without `new` is a TypeError, a script
  `class X extends Host` works, and `PrototypeFor(newTarget, fallback)` gives subclasses their prototype.
- `NewSymbol(description)`, `WellKnownSymbol("iterator")`, `NewError("RangeError", message)` create the values they say.
- `Get`, `Set`, `Has`, `Delete`, `DefineData`, `DefineAccessor`, `OwnKeys`, `GetPrototypeOf`, `Call`, `Construct` run the spec's operations,
  so getters, setters and proxy traps run and may throw `JsException`.
- `Describe(value)` gives the short text used in boundary errors (`number 5`, `an array of 3 items`, `an object with keys id, total`).

## Realms

`engine.CreateRealm()` returns a second realm with its own `Object`, `Array`, … and global. `realm.Evaluate(source, name)` runs a script
in it. Values move between realms freely; each function runs in the realm it was created in. Limits and the job queue are the engine's.

Realms are numbered in creation order (the engine's first realm is 0), and everything the host does through a `JsRealm` (`Get`, `Set`,
`Call`, `Construct`, `Evaluate`, …) names its realm in the record log, so a page with iframes records and replays with any number of
realms, including a host calling a function of one realm with a function of another. Create the realms a page starts with in
`ScriptEngineOptions.Configure`; a realm created while script runs (an iframe element) is recorded as a call and replays.

## Objects that cross, and replay

Every object or function that reaches .NET (a host function's receiver and arguments, the result of `Get`, `Call`, `Construct`, `Evaluate`
and `Await`, a settled value, the promise a rejection tracker names) gets a number the first time it does, and so does what a host
function hands back to script. A host that keeps such an object can use it later from anywhere on the engine's thread: `Call`, `Construct`,
`Get`, `Set`, `Has`, `Delete`, `DefineData`, `DefineAccessor`, `OwnKeys`, `GetPrototypeOf`, `JsPromise.Resolve`/`Reject`/`Result`/`OnSettled`
are all recorded, and a replay repeats them. Arguments may be data, objects that have a number, or plain objects the host just made that hold
either (an event `{ type, target: wrapper }`).

```csharp
JsValue onclick = realm.Get(el.Wrapper, "onclick");              // event handler stored by script, read later
JsObject ev = realm.NewObject();                                  // private to the host until it crosses
realm.DefineData(ev, "type", JsValue.FromString("click"));
realm.DefineData(ev, "target", JsValue.FromObject(el.Wrapper));   // a wrapper script already received
realm.Call(onclick, JsValue.FromObject(el.Wrapper), JsValue.FromObject(ev));
```

A function or wrapper the host made itself (`NewFunction`, `NewHostObject`) cannot be called, or passed to a call, from outside a host
function until it has crossed (a host function returned it to script, or script handed it back to a host function). Inside a host
function it is allowed, and makes that function run again in a replay (`docs/record-log.md`). The record log lists what is left.


## Promises, jobs, tasks

```csharp
JsPromise p = realm.NewPromise();
realm.DefineData(realm.Global, "ready", p.Value);
engine.Evaluate("ready.then(v => print(v))");
p.Resolve(JsValue.FromString("go"));
engine.RunJobs();                                 // runs the reaction

JsValue v = engine.Await(engine.Evaluate("fetchThing()"));       // pumps jobs until settled; throws JsException on rejection
JsValue w = await engine.EvaluateAsync("(async () => 1 + 1)()");  // also waits for host tasks without blocking a thread
```

- `Evaluate`, `RunJobs`, `Call` drain the job queue. `RunUntilIdle` additionally waits for host tasks (below) to finish and runs what they
  resume; `RunUntilIdleAsync` does so without blocking the thread.
- `Await(value)` pumps until the promise settles and returns its value, or throws `JsException` with the reason. A promise that can
  never settle (nothing queued, no host task running) is an error, not a hang.
- A task returned by a host function becomes a promise (`JsMarshal.FromTask`). While the host method runs, a synchronization context
  routes its `await` continuations back to the engine's thread, so the callbacks it makes into script are safe; they run when the
  engine is pumped. The host that calls `Evaluate` (not `EvaluateAsync`) must pump with `RunUntilIdle`/`Await`.
- Unhandled rejections end a run with the rejection's `JsException` unless `ScriptEngineOptions.ThrowOnUnhandledRejection` is false, or the host
  owns the job queue and says it tracks rejections (below).
- A task may settle with something that is not data (a wrapper object, a function, another promise). The record log then makes the host
  function that started it run again in a replay, so keep such host functions deterministic and defined in `Configure`.
- A host task may be complete when it reaches the engine (`Task.FromResult`, a cached task, an `async` method with a synchronous fast path), faulted
  or cancelled, or throw before it returns a task. All of them become a promise that is settled (fulfilled or rejected with the .NET exception as
  a script `Error`) before the call returns, and all of them record and replay exactly like a task that finishes later.
- When the engine explains a failure it replays the recorded run. If that is not possible the plain report stays and gains a note,
  `= note: explanation unavailable: <reason>`: the run cannot be replayed (with the reason from `RecordLog.NotReplayableReason`), the replay
  diverged from the recorded run (with what differed), the replay did not fail the same way, or the rejected promise was not the result
  of an entry call. The error and its headline are never replaced.

## Host-owned job queue

By default the engine drains its own job queue at the end of every entry call. A host with an event loop (a web runtime) owns the queue
instead: it implements `IJsJobQueueHost` on the object it passes as `ScriptEngineOptions.Host`, and promise jobs, `queueMicrotask`
callbacks and its own microtasks share one FIFO (HTML "perform a microtask checkpoint").

```csharp
sealed class Loop : DefaultHost, IJsJobQueueHost
{
    public Queue<Action> Microtasks = new();
    public void EnqueuePromiseJob(HostJob job) => Microtasks.Enqueue(() => job.Run());            // HostEnqueuePromiseJob
    public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Tasks.Enqueue(() => job.Run());
    public bool TracksRejections => true;                       // the host decides what an unhandled rejection means
    public override void PromiseRejectionTracker(JsObject p, bool handled) { /* unhandledrejection / rejectionhandled */ }
}
// after a script: while (loop.Microtasks.TryDequeue(out var m)) m();  engine.ClearKeptObjects();
```

- `HostJob.Run()` (or `ScriptEngine.RunJob(job)`) runs one job as an entry call: limits apply, a throwing job is a `JsException` with its report,
  and the weak-collection point after it works as after any entry call. The jobs are numbered in the order the engine queued them.
- `MakeJobCallback(callback, realm)` and `CallJobCallback(callback, this, args)` are HostMakeJobCallback and HostCallJobCallback (ECMA-262 9.5): the
  engine calls the first when a promise reaction (or a thenable resolution) captures a function, and the second to run it inside the job. Keep
  the incumbent realm in the object `MakeJobCallback` returns (`HostJobCallback.HostDefined`); an override of `CallJobCallback` calls
  `callback.Invoke(thisValue, args)` once. The defaults keep nothing and call the function.
- `PromiseRejectionTracker(promise, handled)` is HostPromiseRejectionTracker: `false` for "reject" (no handler yet), `true` for "handle" (a handler was
  added later). With `TracksRejections` the engine never throws an unhandled rejection at the end of an entry call; without it (and for hosts that
  do not implement the interface) `ThrowOnUnhandledRejection` works as before.
- A module load the host finishes later (or from another thread) is handed over on the engine's thread when the host pumps (`RunHostCompletions`) as a `HostJob` of kind `ModuleLoad`, through `EnqueueModuleLoadJob` (default: the promise-job FIFO); `HostJob.Run()` delivers the module, which is then parsed, linked and evaluated as an entry call. Its `Id` is the load request's number.
- `engine.ClearKeptObjects()` is ClearKeptObjects (9.10.3): call it when the checkpoint ends, so a `WeakRef`'s target can be collected. An engine
  that runs its own queue calls it after every job. The cleanup of a `FinalizationRegistry` is the host's to schedule
  (`EnqueueFinalizationRegistryCleanupJob`), a macrotask rather than a microtask if it likes. Which targets died is still named at a collection
  point (`WantsWeakCollection`), never by garbage-collector timing.
- Record and replay: the log starts with a marker that the host owns the queue; each job the host runs is an entry (`HostJob`, then its number), so a
  replay, which has no host, runs the same jobs in the host's order. A host's own microtasks are recorded as the calls they make into the engine.
  The host methods above are not run in a replay; they must not call into the engine except through `HostJobCallback.Invoke`.

## Running code as an async function body

Hosts that run code written by someone else (an LLM, a user) usually want `await` and `return` at the top level, a fresh scope per call, and
positions that point into the text they were given. `ScriptEngine.EvaluateAsyncBody` does that without a wrapper:

```csharp
JsValue p = engine.EvaluateAsyncBody("const o = await api.getOrder(id);\nreturn o.items.length;", "checkout.js");
JsValue n = await engine.AwaitAsync(p);           // throws JsException with the explained report if the body failed
```

- **Goal.** The text is parsed with the goal of an `AsyncFunctionBody` (`ParseGoal.AsyncFunctionBody`), the one `new AsyncFunction(body)` uses
  (ECMA-262 15.8), as the body of an anonymous `async` function with no parameters. `await` and `return` are valid at the top level; `yield`,
  `super` and `import`/`export` are not; `new.target` is allowed and is undefined. Sloppy unless the text starts with `"use strict"`.
- **Scope.** Every `let`, `const`, `var`, function and class declaration belongs to the call and disappears with it, so two calls never collide
  and the global object gains nothing (an assignment to an undeclared name still creates a global in sloppy code, as anywhere).
  Free names resolve against the global object and the host's globals; `this` is the global object, in strict bodies too.
- **Positions.** The source is not wrapped or shifted: line and column in reports, `err.stack` and `Diagnostic` spans are those of the text
  passed in, so no source map is needed. The body's frame reads `<top-level>` in reports and has no function name in `err.stack`
  (`at checkout.js:2:10`); a frame stitched across an `await` reads `async <top-level>`.
- **Result.** Returns the promise of the body's completion: fulfilled with the `return` value (undefined when none), rejected with a thrown
  error. The call drains the job queue first, so a body that never waits on a host task has already settled. A body waiting on a host task
  returns a pending promise; wait with `Await`/`AwaitAsync`, or pump with `RunUntilIdle(Async)`. With the default
  `ThrowOnUnhandledRejection`, a body that rejected without anyone handling it makes `EvaluateAsyncBody` (or the pump that ran the failing
  continuation) throw `JsException`; a host that awaits the promise it was given gets the same exception from `Await`.
- **Syntax errors.** `EvaluateAsyncBody` throws `JsException` (a `SyntaxError` report) for the first error. `ScriptEngine.CheckAsyncBody(source, fileName)`
  returns every syntax and early error without running, and `CheckAndRepairAsyncBody` applies the syntax-only repair table with the same
  goal and returns the repaired source to pass to `EvaluateAsyncBody`.
- **Record and replay.** The call is an entry call of the log (`AsyncBody`), and `Await`/`AwaitAsync` on its promise is logged, so a failure is
  explained like any other: provenance of the failing value, did-you-mean, locals and the async stack, across any host task that was awaited.

## Modules

Modules come from the host. The simplest host implements `IJsHost.ResolveModule(specifier, referrerId, attributes)`; `engine.EvaluateModule("main.js")` loads the entry and everything it imports through it and returns the namespace object. `InMemoryModuleHost` resolves `./` and `../` specifiers against the importer's slash-separated id:

```csharp
var host = new InMemoryModuleHost().Add("lib/util.js", "export const twice = x => x * 2;")
                                   .Add("main.js", "import { twice } from './lib/util.js'; export const answer = twice(21);");
var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
JsValue ns = engine.EvaluateModule("main.js");
```

### Asynchronous loading: `HostLoadImportedModule`

A web host fetches modules over a network or from a cache, so it answers later. `IJsHost.HostLoadImportedModule(ModuleLoadRequest request)` is ECMA-262 16.2.1.10 (HostLoadImportedModule): the engine calls it for each module a static `import`, `export … from` or `import()` names, and the host finishes the request (FinishLoadingImportedModule) with exactly one call: before it returns, or later from any thread (a task, the event loop).

```csharp
public override void HostLoadImportedModule(ModuleLoadRequest request)
{
    string url = Resolve(request.Specifier, request.ReferrerId);
    _ = Task.Run(async () =>
    {
        try
        {
            (string type, string body) = await Fetch(url);
            switch (request.Attributes.GetValueOrDefault("type"))
            {
                case "json": request.CompleteJson(url, body); break;
                case "css":  request.CompleteSynthetic(url, realm => MakeStyleSheet(realm, body)); break;
                default:     request.Complete(new HostModule(url, body)); break;
            }
        }
        catch (HttpRequestException e) { request.Fail(e); }
    });
}
```

- **Request.** `Specifier`, `Attributes`, `ReferrerKind` (`Script` or `Module`), `ReferrerId` (the importing module's id, null for a script: the `referrerId` of `ResolveModule`), `ReferrerName` (module id, or the script's or async body's file name), `ReferrerSpan` (the specifier literal of a static import, the `import(…)` call otherwise, as offsets into the referrer's source) and `IsDynamic`.
- **Finishing.** `Complete(HostModule)` (source text, parsed by the engine), `CompleteJson(id, json)`, `CompleteSynthetic(id, value)`, `CompleteSynthetic(id, exports)`, `CompleteSynthetic(id, realm => value)` and `CompleteSyntheticExports(id, realm => exports)`, `NotFound()`, `Fail(kind, message)`, `Fail(message)` (a `TypeError`), `Fail(JsValue)` and `Fail(Exception)` (an `Error` naming the .NET type). A second finish throws `InvalidOperationException`. The factory overloads run on the engine's thread when the request is delivered: build script objects there, never on the thread that fetched.
- **Cache.** The engine caches records by `HostModule.Id` (and the id given to a synthetic module) per realm, so every request that resolves to one id shares one module; give the same id for the same module every time. A request that failed is not cached: asking again asks the host again.
- **Delivery.** A request finished before `HostLoadImportedModule` returns continues at once. Otherwise the engine continues on its own thread the next time it is pumped: `RunUntilIdle(Async)`, `Await(Async)`, `EvaluateModuleAsync`, or `RunHostCompletions()` (one non-blocking turn, for a host with its own event loop). A pending request counts as a running host operation, so `RunUntilIdle` waits for it.
- **Entry points.** `EvaluateModule(specifier)` keeps its contract and needs a host that finishes before returning (the default does); with a pending load it throws an `Error` that names `ImportModule`. `ImportModule(specifier)` starts the load and returns the promise of the namespace. `EvaluateModuleAsync(specifier)` is `ImportModule` plus `AwaitAsync`.
- **Order.** The graph loads as the host finishes requests (LoadRequestedModules, 16.2.1.5.1; a long chain of modules is walked from a queue, not by recursion). Evaluation starts when every module has arrived, in the order ECMA-262 gives, and top-level `await` in any module waits across the graph, including for host tasks.
- **Record and replay.** A load the host finished before returning is a `Resolve` event; one it finished later is `LoadPending` and, when delivered, a `LoadDone` entry call (which counts as an entry in the numbering of `StopAfterEntry`). A replay delivers them at the same points without asking the host. Values given to a synthetic module must be data (primitives, arrays, plain objects) for the log to stay replayable; any other value marks the log not replayable, with the reason.

### Import attributes

The attributes of `import x from "m" with { type: "json" }`, `export … from … with {…}` and `import("m", { with: {…} })` reach the host in `request.Attributes`; two requests for one specifier with different attributes are different module requests with different records (ECMA-262 16.2.1.3). `IJsHost.SupportedImportAttributes` is HostGetSupportedImportAttributes: a web host returns `["type"]`. A request that uses another key is not given to the host; the import fails (a `SyntaxError` for a static import, ECMA-262 16.2.1.5.1.1; a `TypeError` for `import()`) with `Import attribute "k" with value "v" is not supported in '<specifier>'` (Node's wording) and a report that points at the import. The default (null) accepts every key and passes it through. What a value means is the host's: `type: "json"` is answered with `CompleteJson` and a module of another type with `Fail` (Node says `Module "x" is not of type "json"`; a browser throws a `TypeError` too). The engine does not check that a source text module was not asked for as JSON.

### Synthetic modules

`CompleteJson` is CreateDefaultExportSyntheticModule over `JSON.parse(text)` (the only export is `default`; invalid JSON fails the import with the `SyntaxError` of `JSON.parse`). `CompleteSynthetic` makes a Synthetic Module Record with the exports you give (a CSS module's `default` is the style sheet object the host makes). A synthetic module is evaluated when created: its bindings are fixed values, it imports nothing, and a namespace object lists its names sorted.

### `import.meta`

`IJsHost.GetImportMetaProperties(moduleId)` (HostGetImportMetaProperties) returns the properties `import.meta` starts with, usually `url`; they are created as data properties in that order. Then `InitializeImportMeta(moduleId, meta)` (HostFinalizeImportMeta) runs, where a host adds what needs a function, such as `resolve` (`realm.NewFunction`). The properties from `GetImportMetaProperties` are recorded and replay; what `InitializeImportMeta` adds is not (a replay runs without the host), so a script that calls `import.meta.resolve` is explained by a replay only if the host defines it in `Configure`.

### `import()` and its referrer

`import()` works in classic scripts, modules, async bodies and in `eval`/`new Function` code. The request's `ReferrerKind` and `ReferrerName` say which, and `ReferrerSpan` is the call. A module's relative specifier is resolved by the host from `ReferrerId`.

### Errors in the module graph

A failing import is reported over the importing code, in the form of the other reports:

```
error[Error]: Cannot find module './util.js' imported from main.js
 --> main.js:1:19
  |
1 | import { x } from './util.js';
  |                   ^^^^^^^^^^^ the host found no module `./util.js`
  |
  = note: imported by module main.js
```

```
error[SyntaxError]: The requested module './lib.js' does not provide an export named 'totl'
 --> main.js:1:10
  |
1 | import { totl, other } from './lib.js';
  |          ^^^^ `totl` is not exported by `./lib.js`
  |                             ---------- this module exports: default, other, total
  |
  = help: did you mean `total`?
```

- `err.message` is V8's (`The requested module … does not provide an export named …`, `… contains conflicting star exports for name …`) or, for a module the host does not have, `Cannot find module '<specifier>' imported from <module id>` (`Cannot find module '<specifier>'` from a script). The suggestions come only from the exports the module has (and, for a missing module, from the modules already loaded).
- A syntax error in a dependency is reported over the dependency's own source, with the note `imported by module <id>`.
- A `ModuleLoadRequest` failed with `Fail(…)` keeps the host's error.

## .NET objects in script

`JsRealm.Install(JsHostType)` creates a class for an exported type (the generator's `XJsBinding.JsType`; `JsExports.InstallAll(realm)` installs
every exported type of the assembly). `realm.Wrap(obj)` returns the script object for a .NET object: the same object each time, with the
members the type exports on its prototype. Only exported members exist in script; `Wrap` of an object whose class was not installed throws
`InvalidOperationException` that says what to install. `NewHostObject(target, prototype)` is the primitive underneath.

## Errors across the boundary

| Direction | What happens |
|---|---|
| .NET exception in a host function | Script sees `Error` with message `<TypeName>: <message>`, a non-enumerable `dotnetType` (the full type name) and a `stack` that lists the .NET frames first (`at Ns.Type.Member (File.cs:38)`), then the script frames. It is catchable. If it reaches C# uncaught it is `JsException` whose `InnerException` is the original and whose `Report` lists the .NET frames. Exception: an `OutOfMemoryException` ends the run instead, as `JsLimitException` (`LimitKind.Memory`) with a report, and script cannot catch it (see [runtime.md](runtime.md), "Out of memory"). |
| Host code throws a specific type | `throw realm.NewException("RangeError", "…")` (or `new JsException(realm.NewError(kind, message))`): script catches an error of that type with V8's `stack`, and an uncaught one reports under that kind. All seven built-in error types are supported (`Error`, `TypeError`, `RangeError`, `SyntaxError`, `ReferenceError`, `EvalError`, `URIError`). |
| Script throw reaching C# | `JsException` with `Value`, `Report`, `Frames`. |
| Argument conversion failure | `TypeError`, message `<Member>: argument '<path>' must be <expected>, got <actual>` (see `js-export.md`). |
| A `JsException` thrown by a host function | Passes through unchanged (`throw new JsException(realm.NewError("RangeError", "…"))`). |

Reports interleave frames: `StackFrameInfo.IsHost` marks a .NET frame (`Function` is the member, `HostLine` its line when the runtime knows it).
Text shows `Member (File.cs:38)` or `Member [.NET]` when there is no line (NativeAOT keeps method names only). JSON adds `host: true` and
`hostLine`. Frames from the engine, the generated bindings and the BCL are left out.

## Threads, agents and workers

An engine is single-threaded and bound to the thread that created it. A host that wants several agents (a window, dedicated and shared workers) creates **one `ScriptEngine` per agent, each on its own thread**, and they all run in parallel. Engines share no mutable static state (see [runtime.md](runtime.md), "Engines on several threads"); what they exchange goes through [structured clone](structured-clone.md): values are copied, and a `SharedArrayBuffer` is shared by reference to the same memory.

- **Thread binding.** Calling an engine from another thread throws `InvalidOperationException` ("This ScriptEngine belongs to another thread...") before anything is touched. `ScriptEngine.Rebind()` moves an idle engine to the calling thread (a worker started on the pool, a window whose UI thread changes); it throws while the engine is running. The async pumping methods (`RunUntilIdleAsync`, `AwaitAsync`, `EvaluateAsync`) follow the awaiting flow: after an `await` they bind the engine to the thread that resumed, as long as it is idle. A host on a UI thread calls everything from that thread; its `SynchronizationContext` delivers host-task continuations through the engine's event loop as before.
- **Terminate and Interrupt.** `ScriptEngine.Terminate()` and `Interrupt()` are the only members that may be called from any thread at any time. The running script stops at its next fuel check (every call, loop back-edge and long built-in; a refill happens at least every 4096 steps) and the entry call throws `JsLimitException` with `LimitKind.Terminated` and a report; script cannot catch it. A blocked `Atomics.wait` wakes at once. `Terminate` is permanent (`IsTerminated`; every later entry call throws the same limit, and the engine's wait-list entries are released), the right call for `worker.terminate()` or closing a window. `Interrupt` ends one run: the request is consumed when it fires, the engine stays usable, and a request made while the engine is idle ends the next run. Both are lock-free (an interlocked flag read at every refill), so they cost nothing on the normal path and cannot race with the run.
- **Delivering events.** `ScriptEngine.Dispatch(Action)` queues work for the engine's thread from any thread (a timer fired, a message arrived); the action runs inside the event loop (`RunUntilIdle`, `Await`, and the async versions), outside any script, and may call script with `Call`. The loop returns when the engine is idle and no host work is pending, so a host that expects a later `Dispatch` holds `StartHostOperation()` (engine thread) and calls `HostOperation.Complete()` (any thread) when the work was dispatched or abandoned. A worker's message loop is therefore: wait for a message, `Deserialize` it, `Call` the script's handler, `RunUntilIdle`.
- **Blocking.** `IJsHost.CanBlock` is per engine: a window's host returns false (so `Atomics.wait` throws `TypeError` there, as in a browser) and a worker's host returns true. `Atomics.waitAsync` works in both.
- **Recording.** Each engine records its own log. A message delivered to a worker is logged as data: `JsRealm.Deserialize` remembers the bytes of the value it built, and when the host passes that value to a script callback the log holds the bytes (callback value kind 2, see [record-log.md](record-log.md)), so the worker replays alone without the sender. Pass each delivered message to one callback. An engine that shared a `SharedArrayBuffer` with another live agent (sent one, or received one) is marked not replayable, with the reason named.
- **Structured clone.** `ScriptEngine.Serialize`, `Deserialize`, `Clone` and `JsRealm.Deserialize`, with `StructuredCloneOptions` (transfer list, host hook, `AllowSharedMemory`, `MaxDepth`) and `IStructuredCloneHost` for platform objects; see [structured-clone.md](structured-clone.md).

## Limits

Script that calls a host function spends fuel for the call like any other call; a loop that calls .NET is bounded by the step limit.
`NewObject(prototype)`, `NewArray` and host-object creation are charged to the memory limit. A script callback invoked from .NET runs
under the same limits and can end the run with `JsLimitException`. The time and cost of the .NET code itself is the host's to bound.

## Errors made by host code

- **Specific types.** `realm.NewError(kind, message)` makes the error object, `realm.NewException(kind, message)` the exception to throw from a host function.
- **Platform errors (`DOMException`).** `realm.NewErrorObject(prototype, name, message)` makes an error object whose prototype is yours (it should inherit `Error.prototype`), with an own non-enumerable `message` and a `stack` captured now as a native error's is: the script frames that are running, without the host function. `name` is the first word of the stack (`AbortError: message`) and the kind of a report; put `name` and `code` on the prototype as accessors, or define them on the result. Throw it with `throw new JsException(JsValue.FromObject(error))`.
- **`CaptureStack`.** `engine.CaptureStack(maxFrames = 10, applySourceMaps = true)` (also on `JsRealm`) returns a `CapturedTrace`: `Frames` (`StackFrameInfo`, innermost first, async frames flagged) and `Text` in V8's format. `Format(header)` gives the whole `stack` text. Called inside a host function it shows who called it; the host function's own frame is left out.
- **Across host tasks.** A host function that returns a `Task` carries an `AsyncStackContext` through the host method's `await`s, so a callback into script made after an `await` shows `at async caller (file:line:col)` frames in `err.stack` and in the report. A host that uses its own queue calls `engine.CaptureAsyncContext()` when it queues work and wraps the callback: `using (AsyncStackContext.Enter(ctx)) engine.Call(fn, …);`. The reverse direction (.NET awaiting a script promise with `AwaitAsync`, then calling script again) uses the same context. See `stack-traces.md`.
- **Source maps.** `engine.UseStackSourceMaps(name => map)` makes `err.stack` and `CaptureStack` print original positions; the default stack is V8's text for the generated code.
- **Boundary errors** keep their form: `<Member>: argument '<path>' must be <expected>, got <actual>`, naming the member, the argument path (`options.items[2].price`) and the types, with the script location in the report.

## Compiling strings: `EnsureCanCompileStrings`

`IJsHost.EnsureCanCompileStrings(CompileStringsRequest)` is HostEnsureCanCompileStrings (ECMA-262 19.2.1.2, 20.2.1.1.1) for a content security policy. It is asked before direct and indirect `eval` and before `Function`, `GeneratorFunction`, `AsyncFunction` and `AsyncGeneratorFunction` compile a string, with the kind, the parameter strings, the body, the whole code text and the arguments as the script passed them (for trusted-types checks). Return null to allow. Return a text to refuse: the call throws `EvalError: Code generation from strings disallowed for this context` (V8's text), and the report adds the label "`eval` is not allowed to compile a string here", the note `refused by the host's code-generation policy: <your text>` and a help line. Throw a `JsException` instead to refuse with another error. The refusal is recorded (`Csp`); allowances cost nothing in the log.

## What changed in other types

`JsValue` gained `AsBoolean`, `AsBigInt`, `AsSymbol`, and `AsString`/`FromSymbol` became public. `JsException` has a public constructor.
`StackFrameInfo` gained `IsHost` and `HostLine`. `ScriptEngine` is `partial`; its new members live in `Hosting/`.
`LimitKind` gained `Terminated`; `ScriptEngine` gained `Rebind`, `Terminate`, `Interrupt`, `IsTerminated`, `Dispatch`, `StartHostOperation`, `Serialize`, `Deserialize` and `Clone`; `JsRealm` is `partial` and gained `Deserialize`.

Added for web hosts (all additive): `ModuleLoadRequest`, `ModuleReferrerKind`, `IJsHost.HostLoadImportedModule`, `SupportedImportAttributes`, `GetImportMetaProperties`, `EnsureCanCompileStrings` (default members, also virtual on `DefaultHost`; `ResolveModule` now has a default that finds nothing), `CompileStringsRequest`, `CompileStringsKind`, `ScriptEngine.ImportModule`, `EvaluateModuleAsync`, `RunHostCompletions`, `CaptureStack`, `CaptureAsyncContext`, `UseStackSourceMaps`, `JsRealm.NewException`, `NewErrorObject`, `CaptureStack`, `CapturedTrace`, `AsyncStackContext`, `AsyncStackScope` and `StackFrameInfo.Original`.
