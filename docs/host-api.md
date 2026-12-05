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
- Unhandled rejections end a run with the rejection's `JsException` unless `ScriptEngineOptions.ThrowOnUnhandledRejection` is false.
- A host task may be complete when it reaches the engine (`Task.FromResult`, a cached task, an `async` method with a synchronous fast path), faulted
  or cancelled, or throw before it returns a task. All of them become a promise that is settled (fulfilled or rejected with the .NET exception as
  a script `Error`) before the call returns, and all of them record and replay exactly like a task that finishes later.
- When the engine explains a failure it replays the recorded run. If that is not possible the plain report stays and gains a note,
  `= note: explanation unavailable: <reason>`: the run cannot be replayed (with the reason from `RecordLog.NotReplayableReason`), the replay
  diverged from the recorded run (with what differed), the replay did not fail the same way, or the rejected promise was not the result
  of an entry call. The error and its headline are never replaced.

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

Modules come from `IJsHost.ResolveModule(specifier, referrerId, attributes)`. `engine.EvaluateModule("main.js")` resolves the entry,
loads its imports through the same call and returns the namespace object. `InMemoryModuleHost` resolves `./` and `../` specifiers against
the importer's slash-separated id:

```csharp
var host = new InMemoryModuleHost().Add("lib/util.js", "export const twice = x => x * 2;")
                                   .Add("main.js", "import { twice } from './lib/util.js'; export const answer = twice(21);");
var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
JsValue ns = engine.EvaluateModule("main.js");
```

## .NET objects in script

`JsRealm.Install(JsHostType)` creates a class for an exported type (the generator's `XJsBinding.JsType`; `JsExports.InstallAll(realm)` installs
every exported type of the assembly). `realm.Wrap(obj)` returns the script object for a .NET object: the same object each time, with the
members the type exports on its prototype. Only exported members exist in script; `Wrap` of an object whose class was not installed throws
`InvalidOperationException` that says what to install. `NewHostObject(target, prototype)` is the primitive underneath.

## Errors across the boundary

| Direction | What happens |
|---|---|
| .NET exception in a host function | Script sees `Error` with message `<TypeName>: <message>` and a non-enumerable `dotnetType` (the full type name). It is catchable. If it reaches C# uncaught it is `JsException` whose `InnerException` is the original and whose `Report` lists the .NET frames. Exception: an `OutOfMemoryException` ends the run instead, as `JsLimitException` (`LimitKind.Memory`) with a report, and script cannot catch it (see [runtime.md](runtime.md), "Out of memory"). |
| Script throw reaching C# | `JsException` with `Value`, `Report`, `Frames`. |
| Argument conversion failure | `TypeError`, message `<Member>: argument '<path>' must be <expected>, got <actual>` (see `js-export.md`). |
| A `JsException` thrown by a host function | Passes through unchanged (`throw new JsException(realm.NewError("RangeError", "…"))`). |

Reports interleave frames: `StackFrameInfo.IsHost` marks a .NET frame (`Function` is the member, `HostLine` its line when the runtime knows it).
Text shows `Member (File.cs:38)` or `Member [.NET]` when there is no line (NativeAOT keeps method names only). JSON adds `host: true` and
`hostLine`. Frames from the engine, the generated bindings and the BCL are left out.

## Platform objects

A Web IDL binding generator (a DOM, a worker global scope) targets this layer instead of `[JsExport]`. It builds, per realm, the objects
Web IDL section 3.7 describes, with the receiver checks and error messages scripts see in a browser. Everything is in `Hosting/Platform/`;
the types are `JsBrand`, `JsHostObject`, `JsInterface`, `JsInterfaceDefinition`, `JsExtendedAttributes`, `JsLegacyPlatformHandler`, `JsPlatform`
and the members of `JsRealm` and `ScriptEngine` listed at the end. `tests/OneEcma.Tests/MiniDom/MiniDom.cs` is a complete example built only on
these (nodes, elements, a NodeList, an HTMLCollection, a dataset, custom elements, a Window global); read it with this section.

### Brands and interfaces

```csharp
static readonly JsBrand Node = new("Node"), Element = new("Element", Node), HtmlDiv = new("HTMLDivElement", new JsBrand("HTMLElement", Element));

JsInterface element = realm.DefineInterface(new JsInterfaceDefinition("Element", Brands.Element) { Parent = node });
element.Attribute("id", self => JsValue.FromString(((El)self.Target).Id), (self, v) => ((El)self.Target).Id = realm.ToDisplayString(v));
element.Operation("getAttribute", 1, (self, args) => /* convert args, call .NET, return a script value */);
JsHostObject wrapper = element.NewObject(netElement);
```

- A **brand** is an interface's identity, created once and shared by every realm. A brand names its parent, so `Implements` is a constant-time
  array compare and an object of `HTMLDivElement` passes an `Element` check.
- `realm.DefineInterface` creates the **interface object** (a function named after the interface, whose [[Prototype]] is the parent's
  interface object) and the **interface prototype object** (whose [[Prototype]] is the parent's prototype or `Object.prototype`), with
  `prototype`, `constructor` and `Symbol.toStringTag` as Web IDL 3.7.1 and 3.7.3 give them, and a global property for the interface object
  (`ExposeOnGlobal`, default true). One interface per brand per realm; `realm.GetInterface(brand)` finds it.
- `iface.NewObject(target, newTarget)` creates a platform object: a `JsHostObject` (so it records like `NewHostObject`; `Target` is the .NET object,
  `Brand` and `Interface` say what it is), charged to the memory limit, remembered as the target's wrapper in this realm. With a `newTarget` the
  prototype comes from `newTarget.prototype`, or from this interface's prototype **in the realm of `newTarget`** when that is not an object.
- Members: `Operation`, `Attribute`, `Constant`, `StaticOperation`, `StaticAttribute`. Property attributes are Web IDL's: operations are
  `{ writable, enumerable, configurable }` methods, attributes are `{ enumerable, configurable }` accessors named `get x`/`set x`, constants are
  `{ enumerable }` on the interface object and the prototype. A read-only attribute has no setter (ignored in sloppy code, a TypeError in strict
  code). `JsExtendedAttributes` adds `Unforgeable` (own, non-configurable property of every instance, one function object per realm),
  `Replaceable`, `LenientThis`, `LenientSetter` and `Unscopable` (listed in the prototype's `Symbol.unscopables`).
- A **[Global] interface** (`IsGlobal`) defines its operations and attributes on the global object itself instead of the prototype (3.7.6, 3.7.7).
- `RequireInstance(value, member, signature, argumentPath)`, `IsInstance`, `TryGetInstance` and `TryGetTarget<T>` give a binding the
  brand-checked conversions of interface-typed arguments.

### Receiver checks

Every operation and accessor checks `this` first: a `JsHostObject` whose brand implements the interface (or a window proxy whose window does) passes
in a type test and an array compare. A `this` of `null` or `undefined` is the realm's global object, which has to implement the interface (3.7.7).
Anything else throws `TypeError: Illegal invocation`, V8's message for a member of an API template, and the report names the interface, the member and
what `this` was:

```
error[TypeError]: Illegal invocation
 --> page.js:2:1
  |
2 | f('id');
  | ^ `this` is undefined here, but Element.getAttribute needs an Element object
  |
  = help: call it on the object, as in obj.getAttribute(...), or bind it first: obj.getAttribute.bind(obj)
  = note: interface member: Element.getAttribute
  = stack: Element.getAttribute [.NET] <- <top-level> (page.js:2)
```

The other errors a binding needs are built by `JsPlatform` with the same layout and the wording below. `err.message` is the headline and `err.stack`
is V8's format.

| Situation | `err.message` | Call |
|---|---|---|
| wrong receiver | `Illegal invocation` | `IllegalInvocation(interface, member, thisValue)` (done for you by `Operation`/`Attribute`) |
| interface without constructor, called or constructed | `Illegal constructor` | `IllegalConstructor(interface, constructible: false)` (done by the interface object) |
| constructible interface called without `new` | `Class constructor X cannot be invoked without 'new'` | the same, `constructible: true` |
| too few arguments | `Element.setAttribute: 2 arguments required, but 1 found.` | `ArgumentsRequired(member, signature, required, found)` |
| argument of the wrong type, at a path | `Node.appendChild: argument 'node' must be a Node object, got an object with key tag` | `ArgumentType(realm, member, signature, "options.items[2].price", expected, actual, hint)` |
| required member or argument absent | `Member: argument 'path' is missing; expected ...` | `ArgumentMissing(...)` |

```
error[TypeError]: Element.scrollTo: argument 'options.top' must be a number (unrestricted double), got string "10"
 --> page.js:2:1
  |
2 | el.scrollTo({ left: 1, top: '10' });
  | ^^^^^^^^^^^ `options.top` is string "10", expected a number (unrestricted double)
  |
  = help: convert the string first: Number("10")
  = note: host function: scrollTo(optional ScrollToOptions options)
  = stack: Element.scrollTo [.NET] <- <top-level> (page.js:2)
```

Operations and accessors are host functions: they run through the same wrapper as `NewFunction`, so a .NET exception becomes an `Error` naming its
type, a `JsException` passes through, and the call and its result are recorded and replayed like any host call (the member name in the log is
`Interface.member`). Hosts convert arguments to IDL types themselves (the engine cannot know the types); `JsPlatform` supplies the errors.

### Constructors, `new.target` and HTMLConstructor

`JsInterfaceDefinition.Constructor` is a `HostConstructor`: it receives the arguments and `new.target` and returns the object. Without one the
interface object throws `Illegal constructor` both ways. `iface.PrototypeFor(newTarget)` and `iface.NewObject(target, newTarget)` apply a script
subclass's prototype; `iface.IsActiveFunction(newTarget)` tells `new HTMLElement()` from `class X extends HTMLElement`. The host decides everything
else, as HTML 3.2.3 "HTMLConstructor" does: look up the custom element definition by `newTarget`, create a new element or take the one being
upgraded from the construction stack, and for an upgrade call `realm.SetPrototypeOf(element, iface.PrototypeFor(newTarget))` and return the same
wrapper. `super()` in the script subclass then receives that object, runs the class's field initializers on it and continues. The mini DOM's
`HtmlConstructor` and `customElements.define` do this in forty lines.

### Iterables, maplike and setlike

- `iface.ValueIterable()` (an indexed getter and a `length`): `@@iterator`, `entries`, `keys`, `values` and `forEach` are the `Array.prototype` functions.
- `iface.PairIterable(pairAt)`: `entries` (also `@@iterator`), `keys`, `values`, `forEach`, and the iterator prototype `%X Iterator%` with
  `next` and the tag `X Iterator`. `pairAt(self, index, out key, out value)` reads the live list, so changes during iteration behave as 3.7.9 says.
- `iface.Maplike(backing, readOnly)`, `iface.Setlike(backing, readOnly)`: `size`, `entries`, `keys`, `values`, `forEach`, `get`/`has`/`set`/`delete`/`clear`
  (`has`/`add`/`delete`/`clear` for a set; `keys` is the very function `values`), and `@@iterator`. They work on the object's backing Map or Set, made with
  `NewBackingMap()`/`NewBackingSet()` and returned by `backing(self)`. The intrinsic functions are captured when the interface is set up, so script
  changes to `Map.prototype` do not reach it, and `forEach` passes the platform object, not the backing store. Declare your own `add`/`set` with
  `Operation` afterwards to replace the default (3.7.11.9, 3.7.12.8).

### Legacy platform objects

An interface with indexed or named properties passes a `JsLegacyPlatformHandler` as `LegacyHandler`; its instances are `JsLegacyHostObject`s,
native exotic objects (not proxies) implementing 3.9.1 to 3.9.6: [[GetOwnProperty]], [[Set]], [[DefineOwnProperty]], [[Delete]],
[[PreventExtensions]] (always false) and [[OwnPropertyKeys]] (indices, visible names, own strings, own symbols), with the named property
visibility algorithm of 3.9.7 (own properties and, unless `OverrideBuiltIns`, prototype properties hide a name), `UnenumerableNamed`, and the
`creating` flag for setters. Override only what the interface has: `SupportsIndexed`/`IndexedLength`/`TryGetIndexed`/`HasIndexedSetter`/`SetIndexed`,
`SupportsNamed`/`TryGetNamed`/`GetSupportedNames`/`HasNamedSetter`/`SetNamed`/`HasNamedDeleter`/`DeleteNamed`. Sparse indices override `IsSupportedIndex` and
`GetSupportedIndices`. The flags are read once when an object is created.

Performance: an object whose interface supports only indexed properties behaves like an ordinary object for every identifier-named key (inline
caches apply), and `list[i]` and `list[i] = v` with a number go straight to the handler without building a key string; named support turns off
the inline caches for that object, because a name can shadow or be shadowed. An unsupported index falls back to the ordinary algorithm, so the
prototype chain still answers. Handler answers are not written to the record log: they must come from state that script changes only through
recorded calls. A .NET exception in a handler becomes an `Error` naming the interface and hook.

### The host-defined global

`ScriptEngineOptions.CreateGlobal` (and `ScriptEngine.CreateRealm(JsGlobalFactory)`, `ReplayOptions.CreateGlobal`) is InitializeHostDefinedRealm
(ECMA-262 9.6): the engine creates the realm's `Object.prototype`, `Function.prototype` and `Array.prototype`, calls the factory, uses the object it
returns as the global object and then installs the other built-ins on it. In the factory define the interfaces (their global properties appear
when the realm is complete) and create the Window with `iface.NewObject`:

```csharp
var engine = new ScriptEngine(new ScriptEngineOptions { CreateGlobal = realm => MiniDomRuntime.Create(realm).WindowObject });
```

While the factory runs `realm.Global` is not set and the other built-ins (`Map`, `Symbol`, `Array.prototype.values`) do not exist, so helpers that need them
(`ValueIterable`, `Maplike`, `PairIterable`, the global property of an interface) wait until the realm is complete. A [Global] interface with a
legacy handler that supports named properties gets the **named properties object** of 3.7.4 between its prototype and its parent's prototype
(`Window.prototype` -> `WindowProperties` -> `EventTarget.prototype` -> `Object.prototype`), whose [[GetOwnProperty]] answers from the handler for the global
object, whose [[DefineOwnProperty]], [[Delete]] and [[PreventExtensions]] fail and whose prototype is immutable. A free identifier then resolves to
a named property after the global object's own properties, as in a browser.

The record log and replay need the same factory: it is part of the world the host rebuilds, like `Configure`. Creating a second realm still marks the
log as not replayable.

### Several realms

Realms share one thread, one job queue and one set of limits, and values cross freely. A brand is realm-independent, so a method of one realm works
on another realm's objects and a `TypeError` is thrown in the realm of the function. Each `JsRealm` has its own wrapper cache: `realm.GetWrapper(target,
create)` returns the platform object that stands for a .NET object in that realm, creating it with the realm's interface the first time, so one .NET
object has one script object per realm, each with its own prototype chain (`TryGetWrapper`, `NewObject` and `NewHostObject` fill the cache). The
host owns the policy (which realm sees which object, access checks between them). `realm.RealmOf(function)` is GetFunctionRealm for `new.target`.

### WindowProxy

`realm.NewWindowProxy(window)` makes the exotic object of HTML 7.2.2 (same-origin behavior): every internal method forwards to the window it
currently stands for, [[PreventExtensions]] fails and the prototype is immutable. `realm.SetGlobalThisValue(proxy)` makes it the realm's
[[GlobalThisValue]] (`globalThis`, top-level `this`, sloppy-mode `this`), while name lookup still uses the window. `JsRealm.SetWindowProxyTarget(proxy, window)`
swaps the window (a navigation) and the proxy keeps its identity. Brand checks see through the proxy. The design, and what a browser still has to add (cross-origin
behavior, the security check of 3.7.6/3.7.7, frames as indexed properties), is in [window-proxy.md](window-proxy.md).

### Added members

`JsHostObject` is no longer sealed and has `Brand` and `Interface`. `JsRealm` gained `DefineInterface`, `GetInterface`, `GetWrapper`, `TryGetWrapper`,
`RealmOf`, `SetPrototypeOf`, `IsConstructor`, `GlobalThisValue`, `SetGlobalThisValue`, `NewWindowProxy`, `SetWindowProxyTarget` and `GetWindowProxyTarget`;
`ScriptEngine` gained `CreateRealm(JsGlobalFactory)`; `ScriptEngineOptions` and `ReplayOptions` gained `CreateGlobal`.

## Limits

Script that calls a host function spends fuel for the call like any other call; a loop that calls .NET is bounded by the step limit.
`NewObject(prototype)`, `NewArray` and host-object creation are charged to the memory limit. A script callback invoked from .NET runs
under the same limits and can end the run with `JsLimitException`. The time and cost of the .NET code itself is the host's to bound.

## What changed in other types

`JsValue` gained `AsBoolean`, `AsBigInt`, `AsSymbol`, and `AsString`/`FromSymbol` became public. `JsException` has a public constructor.
`StackFrameInfo` gained `IsHost` and `HostLine`. `ScriptEngine` is `partial`; its new members live in `Hosting/`.
