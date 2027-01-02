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

- **Cost per operation.** `Get`, `Call` and `Construct` take their arguments as a `ReadOnlySpan<JsValue>` (`params`, so `Call(f, thisValue, a, b)` and a
  caller's stack or array slice both work) and the engine does not copy them into a new array: an array per argument count is reused between calls.
  When nothing is recorded or replayed (the log is not replayable, or the engine is being configured) an operation allocates nothing of its own, and the
  text of an error is built only when there is one. With recording on, each operation also writes its event to the log.
- `TryGetData(target, name, out value)` reads an own or inherited data property without running script and without an event. It is
  for plain fields of objects the host created or knows. It returns `false` for an accessor, a proxy, a platform object with legacy handlers or any other
  exotic object on the prototype chain (use `Get`), and, while the run is recorded, for a value that is an object the log has not numbered yet, so the
  log never misses an object that crossed. A missing property is `true` with `undefined`.
- `NewFunction(name, length, fn)` makes a function; a .NET exception thrown inside it reaches script as an `Error` (below), except an `OutOfMemoryException`, which ends the run with `LimitKind.Memory`.
- `NewConstructor(name, length, construct, out prototype, basePrototype)` makes a class: calling without `new` is a TypeError, a script
  `class X extends Host` works, and `PrototypeFor(newTarget, fallback)` gives subclasses their prototype.
- `NewSymbol(description)`, `WellKnownSymbol("iterator")`, `NewError("RangeError", message)` create the values they say.
- `Get`, `Set`, `Has`, `Delete`, `DefineData`, `DefineAccessor`, `OwnKeys`, `GetPrototypeOf`, `Call`, `Construct` run the spec's operations,
  so getters, setters and proxy traps run and may throw `JsException`.
- `Describe(value)` gives the short text used in boundary errors (`number 5`, `an array of 3 items`, `an object with keys id, total`).

`obj.IsProxy` says that an object is a Proxy exotic object (ECMA-262 10.5), revoked or not, and `obj.IsRevokedProxy` that it has
been revoked. Neither calls a trap or runs script. The target and the handler are not given out, so a host cannot go around a proxy.
Realms share one heap and no wrapper stands between them, so a proxy made in another realm answers the same. A window proxy
(`NewWindowProxy`, guarded or not) is not a Proxy exotic object and answers `false`. A proxy of a function is callable too: ask
`IsProxy` before `JsRealm.IsCallable` when the two are to be told apart.

## Realms

`engine.CreateRealm()` returns a second realm with its own `Object`, `Array`, … and global. `realm.Evaluate(source, name)` runs a script
in it. Values move between realms freely; each function runs in the realm it was created in. Limits and the job queue are the engine's.

Realms are numbered in creation order (the engine's first realm is 0), and everything the host does through a `JsRealm` (`Get`, `Set`,
`Call`, `Construct`, `Evaluate`, …) names its realm in the record log, so a page with iframes records and replays with any number of
realms, including a host calling a function of one realm with a function of another. Create the realms a page starts with in
`ScriptEngineOptions.Configure`; a realm created while script runs (an iframe element) is recorded as a call and replays.

**The current realm of a host call.** `Call`, `Construct`, `Get` and the other operations are ECMA-262 operations, not an entry into the
realm. Between entry calls they run with the `JsRealm` as the current realm. Inside a host function, or anywhere else while script is
running, the current realm stays that of the running function (for a host function, the realm it was made in). A script function or
built-in runs in its own realm either way, so this only shows in what the engine does before reaching one: the TypeError for a value that
is not a function, or for calling or reading a revoked proxy, is of the current realm, whichever `JsRealm` was used (`Evaluate` does run
in its realm). To choose the realm from inside a host function, call the `Reflect.apply`, `Reflect.construct` or `Reflect.get` of that
realm: keep them when the realm is made, before script can replace them.

### Releasing a realm

A frame that is removed or navigates should not stay in memory until the engine goes. `engine.ReleaseRealm(realm)` drops everything the engine
holds of it: global, built-ins, module map, compiled code, inline caches, pooled frames, queued jobs and `Atomics.waitAsync` waiters.

```csharp
JsRealm frame = engine.CreateRealm();
frame.Evaluate(frameScript, "frame.js");
// The frame element is removed, perhaps by a script of the frame itself, through a host function.
engine.ReleaseRealm(frame);
frame = null;   // drop the host's own references too: the JsRealm, its Global, values and HostJobs
```

- **Objects stay usable.** What another realm or the host still references works as before: properties, calls (`JsRealm.Call` too), the
  realm's own `eval` and `Function`, and errors thrown from them, with the same messages and stacks. Script on the stack runs to its end,
  also when it released its own realm.
- **Its jobs never run** unless the host asks (below), as for a document that is not fully active (HTML skips them; ECMA-262 9.5 leaves the host to schedule jobs).
  A job's realm is that of the function it calls, so a page's handler on a frame's promise still runs, and a frame's handler on a page's
  promise does not. Dropped: queued and later promise reactions and `await` continuations, thenable jobs, `FinalizationRegistry`
  callbacks, module loads not yet delivered. A promise that waits on one of them stays pending, so a page function that awaits inside the
  released realm's async function never resumes. A `HostJob` the host already holds says `IsDiscarded` and does nothing when run; drop it.
  Reactions the host registered with `JsPromise.OnSettled` are the host's and still run.
- **A host may keep the promise jobs going:** `engine.ReleaseRealm(frame, ReleasedRealmJobs.RunPromiseJobs)`. The default,
  `ReleasedRealmJobs.Drop`, leaves a page waiting for ever on `await framePromise` or `new Promise(r => r(framePromise))`: following
  another realm's promise is a job that calls that realm's `then` (ECMA-262 27.2.2.2, NewPromiseResolveThenableJob), while
  `framePromise.then(pageHandler)` calls a page function and runs either way. Browsers continue in all three cases.
  - Promise reactions, `await` continuations and thenable jobs that call the released realm's functions are queued and run, those
    queued before the release included. **This runs script of the released realm**, which may queue more; fuel, memory and time
    limits and `Interrupt` apply as to any job, and with the engine's own queue there is no other way to stop it. These jobs draw
    on the same fuel and memory budget as the rest of the engine, and `Interrupt` stops the page's queued jobs with them; a host
    that needs to stop a released frame alone should own the job queue and refuse its jobs as below.
  - A host that owns the job queue receives them and decides for each: `job.FunctionRealm` is the realm of the function the job
    calls, and `job.FunctionRealm?.IsReleased == true` picks out these jobs. `job.Run()` runs it; not calling `Run` refuses it, and
    what waits for it stays pending. (`job.Realm`, the realm that was running when the job was queued, is often the page's.)
  - `job.Callback` is the function of script the job calls: the `then` of a thenable job, the handler of a promise reaction. It is null
    for an `await` resumption, so a host can run the job in which a page follows the removed frame's promise (`Callback` is the frame's
    original `then`) and refuse the frame's own `async` functions. A page can also register that `then` as a handler; run as a reaction
    it gets no `this` value and throws a TypeError at once. Compare by identity with a `then` kept when the realm was made, and run the
    job with `job.Run()`; do not call the function yourself or pass it to script.
  - `FinalizationRegistry` callbacks, module loads and `Atomics.waitAsync` waiters of the realm are dropped either way. Everything
    else `ReleaseRealm` takes (wrappers, the wrapper resolver, weak maps, caches, object guards) is taken either way.
  - The choice is made at the release; releasing the realm again does not change it.
- **Wrappers are forgotten.** An object that was wrapped in the realm and lives on does not keep the realm. Wrappers already held keep
  their members and added properties, but `Wrap` through the released realm returns a new object on every call. Keep the wrapper yourself
  if you need the same one. `GetWrapper` runs its factory on every call and `TryGetWrapper` returns false.
- **Weak maps.** A page that puts a long-lived object, another realm's global say, into one of its `WeakMap`s as a key would stay in
  memory with that object, because the value leads back to the realm. So **call `ReleaseRealm`** when you are done with a realm: it moves
  the entries of every `WeakMap` the realm's constructor has made from the keys into the maps, in time linear in the entries. Every map
  answers as before. What stays as it is:
  - a `WeakMap` that the constructor makes after the release (code of the realm that still runs): it works like a live realm's;
  - a `WeakMap` of a live realm: its key keeps the value, and whatever the value leads to, for as long as the key lives, also when
    nothing else refers to the map;
  - a released realm's map that something still holds: the value of a key that has died stays until the map dies, and a value that
    refers to its key keeps that key alive;
  - private fields and methods that a released realm's class added to another realm's object (through a base class constructor that
    returns it): the object holds them, and with them the realm.

  `WeakSet`, `WeakRef` and `FinalizationRegistry` do not keep a released realm through a long-lived key or target.
- **Use after the release.** What surviving code caches about the realm's objects when it uses them afterwards can keep the realm
  in memory until the engine next releases a realm.
- **The `JsRealm`** still creates values, errors and platform objects and makes calls (host members of surviving objects need that), and
  `IsReleased` is true. Its `Evaluate` methods throw `InvalidOperationException`: a released realm takes no new source from the host.
- The main realm cannot be released (`ArgumentException`). Releasing twice does nothing. The realm's number is not used again.
- The allocation limit counts what was requested, so releasing gives nothing back.

What can still keep a released realm in memory: a reference from another realm or from the host (including a `HostJob`,
`ModuleLoadRequest` or `JsRealm`, and `HostData` or platform objects that point at it); a host task that has not completed and will settle
one of its promises; until `ClearKeptObjects`, a `WeakRef` target in an engine whose host owns the job queue; and an inline cache that
script fills by using one of its objects after the release, until the site sees something else or another realm is released. A realm made
by script alone (`$262.createRealm`) has no `JsRealm` to release.

### Dropping an engine

An engine is collected like any other object once the host lets go of it, with one exception: each .NET object wrapped in it (`Wrap`,
`NewHostObject`) keeps it in memory for as long as the .NET object lives. If wrapped objects outlive the engine (a service shared by
many engines, say), call `engine.ReleaseWrappers()` before dropping it, also on a `ReplayResult.Engine` whose setup wraps them. Wrappers
already made keep working; from then on `Wrap` returns a new object on every call, and a run that wraps one afterwards cannot be replayed.

### Objects that hold their wrappers

The engine finds the wrapper of a .NET object in a weak table. When the .NET objects refer to one another (a list object that refers to
its element), a script can link their wrappers into a long chain of such table entries: each wrapper refers to the list of the next
element, and only that list refers to the element. The .NET collector takes quadratic time over such a chain, with every thread stopped,
and no engine limit can intervene: from 6,000 links a full collection takes many seconds.

An object that implements `IJsWrapperHolder` holds its wrappers itself, by an ordinary reference, instead of having a table entry, and
such a chain costs no more than any other object graph:

```csharp
private JsWrapperSlot _wrappers;
ref JsWrapperSlot IJsWrapperHolder.WrapperSlot => ref _wrappers;
```

For a class exported by reference, `[JsExport(HoldsWrappers = true)]` makes the generator write both lines; the class and the types
it is nested in must be `partial` and not generic (OE1009 says so otherwise). One field serves a class and everything derived from it.

**It is off by default because of copies.** A shallow copy of an object (a record's `with`, `MemberwiseClone`, a cloning library that
copies fields) copies the field. The copy then keeps the original's wrappers, and with them their realm and engine and everything
script reached from them, in memory until the copy is wrapped itself or is collected. Turn it on for objects that are not copied, or
call `engine.ReleaseWrappers()` before dropping an engine whose wrapped objects may have been copied. The field takes no part in a
record's equality.

Not covered: classes without it, generic classes and classes nested in them, objects seen through an exported interface, and objects
of types you cannot change (framework and third-party types passed to `NewHostObject`).

Without copies, wrappers, their identity per realm, `ReleaseRealm`, `ReleaseWrappers` and what keeps an engine in memory are the same
with and without the interface. One object may be shared by engines on several threads.

### Wrappers the host keeps

An entry in the weak table costs more than the wrapper it finds, mostly in collection time. A host that makes many short-lived
wrappers (the nodes of a document) can keep each on its own object, tell the realm not to remember it, and register a resolver so that
`Wrap`, `TryGetWrapper` and `GetWrapper` still find it:

```csharp
sealed class Node
{
    public JsHostObject? Wrapper;
}

realm.SetWrapperResolver(target =>
    target is Node node && node.Wrapper is { } kept && ReferenceEquals(kept.Target, node) ? kept : null);

var node = new Node();
node.Wrapper = nodeInterface.NewObject(node, null, remember: false);
```

- The resolver is per realm and set once. It is asked first; when it returns null the realm looks at what it remembers itself.
- For one object it returns the same wrapper for as long as script could see it. A host with several realms keeps one per realm.
- It only looks up: it runs no script and calls none of the three lookups of its realm, which throw while it runs. `Wrap`,
  `TryGetWrapper`, `GetWrapper` and `SetWrapperResolver` throw while another thread is inside the engine.
- The engine does not check that the wrapper's interface suits the object's .NET type; that is the host's to get right.
- Each answer is checked. A wrapper of another .NET object (a copy that carries its original's field), an object that
  `JsInterface.NewObject` did not make, a wrapper of another engine and a wrapper of another realm are refused with an
  `InvalidOperationException`. To share one object between realms, as same-origin documents do, pass a second argument that says
  which other realms' wrappers this realm may hand out; script of this realm then reaches that realm's object and prototypes.
  A wrapper of a released realm is refused even so: the resolver returns null for one.
- An answer is ignored when the realm is released while the resolver runs, or when the wrapper's interface was taken back
  because the deferred value's delegate that defined it failed.
- `ReleaseRealm` and `ReleaseWrappers` drop the resolver (a lookup after `ReleaseWrappers` makes the run not replayable). The host drops the wrappers it keeps for a released realm, or they keep
  the realm alive.
- A replay does not log its answers: set a resolver on the replay's realms too if host functions run again there.

## When the time zone or locale changes

The engine reads `IJsHost.TimeZoneId` and `IJsHost.DefaultLocale` when script first needs them and keeps the answers, so
that a run and its replay agree. A long-lived host, such as a page whose user changes a system setting, says so:

```csharp
sealed class PageHost : DefaultHost
{
    public string Zone = "Europe/Paris";
    public override string TimeZoneId => Zone;
}

var host = new PageHost();
var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
engine.Evaluate("globalThis.d = new Date(0); d.getHours()");   // 1

host.Zone = "Asia/Tokyo";
engine.ReloadHostDefaults();
engine.Evaluate("d.getHours()");                               // 9, the same Date object
```

- `Date` (objects made earlier too), `Temporal.Now`, the `toLocale*` methods and newly made `Intl` objects use the new
  zone and locale, in every realm of the engine. An `Intl.DateTimeFormat` or `Temporal.ZonedDateTime` made before keeps
  the zone it was made with.
- One call covers both values; it takes no argument, because the values come from the host.
- Call it between calls into the engine or from a host function. It runs no script and no jobs. Called while script runs
  from anything else (a job callback, a promise reaction, an `IJsHost` member) it takes effect, but the run can no longer
  be replayed.
- It is operation 22 of the [record log](record-log.md), so a replay changes over at the same point and reads the values
  from the log.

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

**When a replay runs a host function again.** A replay normally runs none of your host functions: it gives script what was recorded. A
function is run again when the log cannot hold what it returned or threw. An error of the engine that it throws is held when the function made
it during that call, with `NewError`, `NewException`, or `NewErrorObject` and a prototype of your own that has reached .NET, and left it
as it was; or when it is an error that has already reached .NET, such as an argument. In both cases it must have made no other error
during the call. These are not held, and run the function again:

- an error object of **another engine**, such as a `JsException` from a second `ScriptEngine` that your function let out;
- any other thrown object that is not plain data, for example one that holds a function;
- an error that a nested host function made, or one thrown together with others that were made and dropped;
- an error made before the call (in `Configure`, say), or one of script's that your code only met as a `JsException`;
- an error you made and then changed with `Set`, `DefineData` or `DefineAccessor`, or one that holds an accessor, a symbol key or an
  object that is not data.

A function that runs again sees the state your program has at replay time, and the calls that were not run again did not change it. So
**a host function that keeps state can do something else the second time.** The replay then differs from the recording; it reports
a divergence where it can see one, which is not everywhere. Where that matters, make such a function decide from its arguments alone, or catch the exception in it and throw a new error of this engine
(`throw realm.NewException("RangeError", e.Message)`).


## Buffers

A host that implements Web IDL bindings meets buffer source types (3.2.25): `ArrayBuffer`, `SharedArrayBuffer` (`[AllowShared]`), typed arrays and `DataView`. `JsRealm` has the pieces to take them in, fill them, return them and make new ones without copying through strings.

```csharp
// crypto.getRandomValues(view): fill the caller's view in place and return the same object.
realm.DefineData(crypto, "getRandomValues", JsValue.FromObject(realm.NewFunction("getRandomValues", 1, (_, args) =>
{
    JsObject view = args[0].AsObject ?? throw realm.NewException("TypeError", "argument 1 is not a buffer view");
    if (!JsRealm.IsTypedArray(view)) throw realm.NewException("TypeMismatchError", "not an integer array");
    host.FillRandom(realm.GetWritableBytes(view));     // exactly the view's bytes, no copy
    return args[0];                                    // the same object
})), JsAttributes.Method);
```

| Need | API |
|---|---|
| What is it | `JsRealm.IsArrayBuffer`, `IsSharedArrayBuffer`, `IsTypedArray`, `IsDataView`, `IsBufferSource` (static) |
| Buffer state | `IsDetached`, `IsShared`, `IsResizable`, `GetBufferByteLength`, `GetMaxByteLength` (static; a view answers for its buffer) |
| View state | `JsRealm.GetViewInfo(view)` -> `JsViewInfo`: `Buffer`, `ByteOffset`, `ByteLength`, `Length`, `ElementSize`, `Kind` (`JsTypedArrayKind?`, null for a DataView), `IsDataView`, `IsOutOfBounds`, `IsLengthTracking` |
| Bytes | `GetBytes(obj)` (`ReadOnlySpan<byte>`), `GetWritableBytes(obj)` (`Span<byte>`), `GetWritableMemory(obj)` (`Memory<byte>`), `WriteBytes(obj, source, offset)` |
| Make | `NewArrayBuffer(length, maxByteLength?)`, `NewArrayBuffer(byte[])` (adopts the array, no copy), `NewArrayBuffer(byte[], charge)` (the same, optionally without charging an array the host has charged itself), `NewArrayBuffer(byte[], length, charge)` (over the first `length` bytes of the array only), `NewArrayBuffer(ReadOnlySpan<byte>, maxByteLength?)` (copies), `NewSharedArrayBuffer(length, maxByteLength?)`, `NewTypedArray(kind, buffer, byteOffset, length?)`, `NewTypedArray(kind, length)`, `NewDataView(buffer, byteOffset, byteLength?)` |
| Detach | `Detach(buffer, detachKey)`, `SetDetachKey(buffer, key)` |
| Host-managed size | `NewResizableArrayBuffer(bytes, length, max, resize, charge)`, `SetArrayBufferData(buffer, bytes, length)`, `NewSharedArrayBuffer(source, length)`, `NewSharedArrayBuffer(source, max, step)`, `TryGrowSharedArrayBuffer(buffer, delta, out previous)` |

- **The bytes of an object.** For a buffer they are its `byteLength` bytes; for a typed array or DataView exactly the bytes the view covers (`[[ByteOffset]]` for `ByteLength` bytes), also for a length-tracking view over a resizable buffer. A detached buffer, and a view that is out of bounds (IsTypedArrayOutOfBounds 10.4.5.14, IsViewOutOfBounds 25.3.1.3: detached, or the resizable buffer shrank below the view's end), have no bytes: `GetBytes`, `GetWritableBytes`, `WriteBytes` throw a `JsException` (`TypeError`, which script can catch) that says which, and `GetViewInfo` reports length 0 and `IsOutOfBounds`. A value that is not a buffer source is an `ArgumentException`.
- **A buffer over part of an array.** `NewArrayBuffer(bytes, length, charge)` makes a fixed-length buffer over the first `length` bytes of the array. Script, views, copies (`slice`, `transfer`, structured clone) and `GetBytes` see only those bytes, and nothing script does changes the rest. A host that keeps spare room at the end of an array grows the buffer without copying: it detaches the buffer and makes a new one over the same array with a larger length. The detached buffer and its views no longer reach the array. The bytes past the old length are not cleared: once the buffer grows, script reads whatever the host's array holds there, so clear them first unless they are meant to be seen. `charge: true` charges the whole array each time, not only `length`; a host that makes several buffers over one array charges it once itself, with `ChargeMemory`, and passes `false`. A replay does not run a host function again merely because it detached or made a buffer. A function that changes which buffer or length the host hands out and returns only data (a `grow` that returns a page count) must be made with `NewFunction(..., runAgainInReplay: true)`, or the replay diverges. A function that runs again must make its buffer with the same bytes and length.
- **No copy, short lifetime.** The span is the engine's block. A `resize`, `transfer`, `Detach` or `grow` replaces or drops it, so do not keep a span or `Memory` across anything that can run script. A SharedArrayBuffer's bytes may be written by another agent while the host reads them; nothing orders those accesses, as for any shared memory, and the engine does not log or replay what other agents write.
- **Charging.** Every buffer made through these methods is charged to `MaxAllocatedBytes` before it is allocated, as `new ArrayBuffer(n)` is (a growable SharedArrayBuffer is charged at its maximum, a resizable ArrayBuffer at its current length and again on each resize); `NewArrayBuffer(byte[])` and `NewArrayBuffer(byte[], length, charge)` charge the whole array's length, unless `charge` is false. Over the limit throws `JsLimitException`.
- **How much a realm holds.** `TrackArrayBuffers()`, right after the realm is created, then `LiveArrayBufferBytes()`: the current byte lengths of the realm's buffers that .NET has not collected, shared memory once. A buffer belongs to the realm of the constructor, method or host call that made it. Collect first for the reachable bytes; the figure depends on the collector, so give it to script only through a host function.
- **Detaching** is DetachArrayBuffer (25.1.3.5): `byteLength` reads 0, `detached` is true, views report length 0 and methods that need their bytes throw `TypeError`. Detaching a detached buffer does nothing; detaching a SharedArrayBuffer is an `ArgumentException`. A buffer made with a detach key (`SetDetachKey`) only detaches for `Detach(buffer, sameKey)` (SameValue); otherwise a `TypeError`. Script's `transfer` and `transferToFixedLength` pass no key, so they throw a `TypeError` on such a buffer and leave it as it was. A transfer for HTML's structured clone is `Detach` after the bytes have been taken.
- **Replay.** A replay does not run host functions, so what a host function wrote into a script's buffer has to be in the log (see `record-log.md`, "Buffer writes"). `GetWritableBytes` / `GetWritableMemory` inside a host function are logged when the function ends, as the bytes the view covers then; `WriteBytes` and `Detach` are operations and are logged wherever they are made. A host function that returns the buffer or view it was given returns that object by number in the replay. Rules for the host: take the span of the object script gave the function (not of its `.buffer`, which has no number); finish writing before the function returns (a write after that, or from a task's continuation, is not seen: use `WriteBytes`); a span taken outside any host function makes the log not replayable. A buffer the host made itself and script has not seen is private: writes to it are not logged, and a host function that returns it runs again in a replay, which rebuilds it.
- **`[JsExport]`.** Exported members take and return `JsObject` (passed through) for buffer sources; the bytes are reached through `JsRealm` as above. The generator has no `byte[]`/`Memory<byte>` parameter type on purpose: a copy would give up the in-place semantics that make the replay rule above work, and an exported method has no realm to take a span from.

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

### A host with its own event loop

`RunHostCompletions()` takes one turn: it runs what has finished, without waiting for the rest, and returns true when nothing is
outstanding. An idle loop learns from `HostWorkReady` that there is a turn to take:

```csharp
using var wake = new AutoResetEvent(false);
engine.HostWorkReady += () => wake.Set();          // on any thread: wake the loop, nothing else
engine.Evaluate("globalThis.done = fetchThing();");
while (!engine.RunHostCompletions()) wake.WaitOne();
```

- **When.** The event is raised when work from outside is queued into an empty queue (outside a call on that thread), on
  subscribing while work is left, and whenever an outermost call into the engine ends, however it ends, with work left: queued
  host work (completed tasks and async iterator steps, `Dispatch`ed actions, completed `HostOperation`s, module loads,
  `Atomics` notifications and timeouts) or promise jobs still in the engine's own queue.
- **Calls with nothing to do** happen. Use a flag that stays set until the loop reads it (an event, a semaphore, a message), and
  clear it before pumping, not after.
- **A spent limit.** An engine whose fuel or other limit is spent for good throws from every pump and raises the event again each
  time; stop pumping it.
- **One at a time.** An engine's handlers are never entered while they are running. What is raised meanwhile is delivered by one
  more call a moment after they return, on a pool thread, so a handler that enters the engine neither recurses nor spins. It should
  return promptly. Engines do not affect each other.
- The handler runs on the thread that completed the work or made the call, or on a pool thread, never in the middle of a call on
  that thread. It should only wake the loop: a call into the engine from it is an ordinary one, refused while another thread is
  inside.
- For the timeout of an `Atomics.waitAsync` on shared memory a timer runs while there is a handler; it reads
  `IJsHost.MonotonicMs` on its own thread, so a host clock of your own must allow that.
- An exception from the handler is caught and dropped, and the handlers after it are not called. While work is left the event is
  raised again after a pause, a hundredth of a second at first and doubling up to a second, until a call returns.
- A terminated engine raises it no more, though a call under way on another thread may still arrive. Releasing a realm changes
  nothing: the pump disposes of that realm's work. Unsubscribe to stop the calls; an engine needs no disposal.
- **What to hold.** Keep a reference to the engine for as long as you want its work run. Subscribing does not keep it alive, nor
  does the pause after a handler that threw, so work queued in an engine nothing refers to can be lost with it. A call due after a
  handler that returned does hold the engine, so a handler that pumps an engine whose pumps always fail keeps it alive and busy:
  unsubscribe or `Terminate` it.
- `RunUntilIdle`, `Await` and their async forms do not use the event and work as before; the handler is called while they run too.
- The event is not recorded, and a replay does not raise it.

## Following who set work in motion

A host that grants different capabilities to different code needs to know whose code led to a call. `CaptureStack` answers that while the
callers are still on the stack. It cannot once the work goes on in a later job: after module B's first `await`, the module that called
B without awaiting it is gone. `ScriptEngineOptions.CaptureJobContext` closes that gap. The engine asks the hook for an opaque value
whenever it sets up work that runs later, and makes that value current (`ScriptEngine.JobContext`) while the work runs.

```csharp
// Here a context is the set of sources that had a hand in the work; the host allows what all of them may do.
static ImmutableHashSet<string> Parties(ScriptEngine engine) =>
    ((engine.JobContext as ImmutableHashSet<string>) ?? [])
        .Union(engine.CaptureStack(int.MaxValue).Frames.Where(f => !f.IsHost && !f.IsNative).Select(f => f.Source.Name));

var engine = new ScriptEngine(new ScriptEngineOptions
{
    CaptureJobContext = realm => Parties(realm.Engine),
    Configure = e => e.DefineGlobalFunction("deleteFile", 1, (_, args) =>
    {
        Demand(Parties(e), "delete");
        ...
    }),
});
```

Combine the stack with the current context, as above. Many of the engine's own steps have no script on the stack, and a hook that looked
only at the stack would forget where the work came from. Ask for every frame: a short capture lets deep recursion push a caller out of
sight. Leave `ProperTailCalls` off (the default), since a tail call removes its caller's frame.

### When the value is captured

| Work | Captured when | Current while it runs |
|---|---|---|
| `then`, `catch`, `finally`, `await`, `for await`, `await using`, `Array.fromAsync`, async iterators over sync ones, `Promise.all`, `allSettled`, `any`, `race` | the reaction is registered, not when the promise settles | the value of the registration |
| resolving a promise with a thenable | the resolve function is called, or the async function returns | the value of the resolver, for the call of `then` |
| async generator `next`, `return`, `throw` | the request is made, also while the generator is busy | the value of the request being served, including after each `await` inside it |
| `import()`, static imports, host module loads that finish later | the module is asked for | the importer's value, for the host's loader, evaluation and what follows |
| a module that waits for a top-level `await` below it | it is first imported | the value of that import |
| `FinalizationRegistry` callbacks | `register` | each callback runs under the value of its own registration |
| `Atomics.waitAsync` | the reaction on its promise is registered | the value of the registration |
| a host function that returns a task | the function is called | that value, in the method's continuations, the callbacks they make and the settlement |
| `JsRealm.NewPromise` | the promise is made | see below |
| `ScriptEngine.Dispatch` from inside the engine | the action is queued | that value |
| `CaptureAsyncContext` and `AsyncStackContext.Enter` | the context is captured | that value, inside the scope |

A host that owns the job queue (`IJsJobQueueHost`) gets the same behaviour: each `HostJob` carries its value. The engine provides no
timers and no `queueMicrotask`. A host that does can queue through the engine (`OnSettled` on a resolved promise, or `Dispatch`), which
captures by itself, or keep its own queue and use `CaptureAsyncContext`.

A promise the host settles from script, from a job or from a continuation of one of its asynchronous methods settles under the current
value: whoever settles it sets what follows in motion. Settled from a task of the host's own, with no script behind it, it keeps the value
it was made under.

### Rules

- The previous value comes back when a job ends, also when it throws, hits a limit or is interrupted, and when an outermost entry call ends.
- The host may set `JobContext`, for example around an entry call. Work set up during the call is captured while it is current.
- Inside a host function that returns a task, a context also flows with .NET's `ExecutionContext`: the function's continuations, and the tasks
  and timers it starts, have the context of the script that called it, and an entry call made there runs under it. The same holds inside
  `AsyncStackContext.Enter`.
- A **synchronous** host function passes nothing on. When it starts a task or a timer that calls into the engine later, that call starts from
  what the host has set, normally null, and not from the script that called the function. Take `CaptureAsyncContext` in the function and wrap
  the later call in `AsyncStackContext.Enter`.
- Setting `JobContext` replaces a context that flowed in, but only in the .NET flow that sets it: a value set inside an `async` method is not
  seen by its caller. Set it in the method that makes the entry call, right before the call. A host that enters the engine from such code on
  its own behalf can wrap the call in `AsyncStackContext.Enter(null)`, which leaves behind everything that flowed in.
- **A timer, a thread or a token registration made in such a flow keeps reading that context.** `ExecutionContext` goes with `new Timer`,
  `new Thread`, `Task.Run` and `CancellationToken.Register`, so one made anywhere in a task-returning method (before or after an `await`), or
  inside `AsyncStackContext.Enter`, reads the context of that call for as long as it lives, whatever is running by then. A watchdog that
  asks what it is about to stop must be made outside: under `ExecutionContext.SuppressFlow()` (for a token, `UnsafeRegister`, cancelled from
  such a thread or timer). What a limit ended is also on the exception, `JsLimitException.JobContext`.
- The hook runs on the engine's thread. It may read `JobContext` and `CaptureStack`. Running script or calling into the engine throws `InvalidOperationException`.
- If the hook throws, the run ends with a `JsLimitException` of kind `LimitKind.JobContext` that script cannot catch, and the work being set up is discarded. Such a run cannot be replayed.
- Script cannot see the value. Fuel and memory charges and the record log are the same with and without a hook. A replay has no host: it never calls the hook, and `JobContext` is null there.
- A report about a thrown value that is not an `Error` reads plain data properties only while a hook is set: a getter or proxy trap would run after the work that installed it had ended. A run that needed one is marked as not replayable.

### What it does not track

The value says who set work in motion, not where data came from. A function, a getter or a `then` method that one party installs on a
shared object (`Object.prototype.then`, say) and another party later calls runs for the party that calls it, as it would synchronously.
A host capability passed around as a value carries no author, so a registry or a stack of disposers that one party made and another
fills or runs acts for the one who fills or runs it. The same goes for built-ins that keep a function and call it later: `map`, `filter`, `flatMap` and the
other lazy methods of `Iterator.prototype`, `defer` and `adopt` on `DisposableStack` and `AsyncDisposableStack`, bound functions and `Proxy`
handlers run for whoever sets them off, not for whoever supplied the function. A host for which that matters has to wrap them. Host code that stores a script function and calls it from an event of its own gets
the value current at that moment unless it captured one.

## Guarding objects

A host that runs code of different trust in one realm can have the engine ask it before script changes an object. Freezing is not the
same: it also stops the code that owns the object, gives a plain `TypeError`, and does not reach the entries of a `Map` or a `Set`.

```csharp
var owners = new Dictionary<JsObject, object?>();           // who may change what is the host's decision

JsMutationGuard guard = mutation =>
{
    if (!Equals(engine.JobContext, owners[mutation.Target]))   // or engine.CaptureStack(), to see who is running
    {
        throw realm.NewException("TypeError", $"{mutation.Kind}: this object belongs to another module");
    }
};

realm.GuardObject(classPrototype, guard);                    // for example at the end of a module's body
owners[classPrototype] = engine.JobContext;
```

The guard is called before the change with a `JsMutation`: the object (`Target`), the `Kind` and the `Key`. Returning allows the
change. Throwing refuses it: nothing has changed, and script gets the error, which it can catch.

| `JsMutationKind` | Asked before | `Key` |
|---|---|---|
| `DefineProperty` | a property is added, written or reconfigured: assignment in every form (compound, `++`, destructuring, `for-in` and `for-of` targets), inherited and `super` writes that land on the object, `Object.defineProperty` and `assign`, `Reflect`, `__defineGetter__`, `__defineSetter__`, class fields added to it, array methods, the setters and `var` declarations of a guarded global | property key |
| `DeleteProperty` | `delete`, `Reflect.deleteProperty`, array methods | property key |
| `SetPrototype` | the prototype is replaced, `__proto__` included | none |
| `PreventExtensions` | `Object.preventExtensions`, and the first step of `seal` and `freeze` | none |
| `AddEntry`, `DeleteEntry`, `ClearEntries` | `Map`, `Set`, `WeakMap` and `WeakSet` methods | entry key or value; none for `clear` |
| `AddEntry` | `use`, `adopt` and `defer` of a `DisposableStack` or `AsyncDisposableStack` | the resource (`use`, `adopt`); the function (`defer`) |
| `ReleaseEntries` | `dispose`, `disposeAsync`, `[Symbol.dispose]`, `[Symbol.asyncDispose]` and `move` of those stacks | none |
| `AddEntry`, `DeleteEntry` | `FinalizationRegistry.prototype.register` and `unregister` | the target (`register`); the token (`unregister`) |
| `SetTime` | a `Date` setter | none |
| `Recompile` | `RegExp.prototype.compile` (`lastIndex` is a property) | none |

- A question is about an attempt: the object may still refuse the change (a read-only property), or the change may leave it as it was
  (`set.add` of a value it has).
- A refused `dispose` or `move` leaves the stack as it was and runs no disposer; `disposeAsync` rejects its promise with the refusal.
  Disposing an already disposed stack, and `use(null)` or `use(undefined)` on a `DisposableStack`, change nothing and ask nothing.
  `using x = stack` disposes a guarded stack through its method, so it is asked; the resources a `using` declaration holds are in
  no object, so adding and disposing them asks nothing. The engine's own removal of a collected target's registration before its
  cleanup callback is not asked about.
- One question is asked per change, at the point of the change: arguments are converted and getters have run before it, and what is
  changed is what was asked about. A built-in that makes several changes (`sort`, `splice`, `push`, `Object.assign`, `freeze`) asks
  before each and stops at the first refusal; the changes it made before that stay.
- The guard must not run script or call into the engine; that throws `InvalidOperationException`. It may read `JobContext`, take
  `CaptureStack` (which then includes the built-in making the change), use `TryGetData`, and create the error it throws.
- Changes the host makes through the .NET API (`Set`, `Delete`, `DefineData`, `DefineAccessor`) are not asked about. Script that such a
  change runs (a setter, a proxy trap) is, and so is everything a `Call` or `Construct` runs, a built-in function included.
- Guarding a proxy guards its target, and guarding a window proxy guards its current global, which a navigation replaces. Writes
  through a proxy of a guarded object are asked about with the target.
- Guarding again replaces the guard; there is no way to remove one (a guard may simply return). The guard holds the object no longer
  than the object lives, and `ReleaseRealm` drops the guards made through that realm.
- Objects without a guard cost nothing. A guarded array gives up the fast paths for writes; reads of guarded objects are unaffected.

**Replay.** A replay calls no guard: each refusal is in the record log. To stay replayable:

- guard objects script has received (an argument of a host function, a value an engine call returned), or guard in
  `ScriptEngineOptions.Configure`;
- refuse by throwing an error the guard creates there and then (`NewException`, or `NewErrorObject` with a prototype script has
  received), plain data, or any exception that is not a `JsException`.

Otherwise the run is marked not replayable and `NotReplayableReason` says why.

**Not covered.** A guard does not stop changes to:

- the contents of an `ArrayBuffer`, `SharedArrayBuffer`, typed array or `DataView` (writes, `resize`, `transfer`, `Atomics`); the
  ordinary properties of such an object are covered;
- the position and state of iterators (those of arrays, strings, collections, `RegExp` matches, segments, iterator helpers and
  platform objects included), generators and async generators;
- the state and reactions of promises;
- revoking a proxy made by `Proxy.revocable`;
- the legacy static properties of `RegExp` (`RegExp.input`, `RegExp.$_`), which matching and their setters change;
- private fields, variables, module bindings and closures, which only the code that declares them reaches (a parameter of a sloppy
  function still changes the matching element of its `arguments` object);
- what a host object's own setters and methods do in .NET. A legacy platform object's named and indexed setters and deleter are asked
  about.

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

## Running one source in many engines

A host that makes a new engine for each page or request would parse the same files again in every one. `PreparedSource` parses a source once;
any number of engines then run it, on any thread, at the same time or later:

```csharp
// Once per file, on any thread: while it downloads, or while other scripts run. No engine is needed.
PreparedSource vendor = PreparedSource.Script(vendorText, "https://example.com/vendor.js");
PreparedSource app = PreparedSource.Module(appText, "https://example.com/app.js");

// In each engine.
var engine = new ScriptEngine(new ScriptEngineOptions { Host = new InMemoryModuleHost().Add(app) });
engine.Evaluate(vendor);                                  // or realm.Evaluate(vendor)
engine.EvaluateModule("https://example.com/app.js");
```

A host with its own module loading completes a load with `new HostModule(preparedModule)`.

- **Same behaviour.** Running a prepared source gives the values, errors, reports, `err.stack`, limits, fuel and memory bills and record log
  that running its text gives. The log holds the text, so a replay needs nothing prepared.
- **Errors.** Preparing does not throw for a syntax error. `HasErrors` and `Diagnostics` tell the host, and an engine that runs the source
  throws the same `SyntaxError` at the same moment as for the text (such a source is parsed again by each engine that runs it).
- **Names.** The name is part of what is prepared (the file name of a script, the id of a module). Prepare a text again to use it under another
  name. To run a source that needed syntax repair, prepare `RepairResult.Source`.
- **What is shared.** The syntax tree, and from the second evaluation of the source on, its bytecode: instructions, source positions,
  constants (numbers, strings, BigInts) and declaration lists, which nothing writes to. The first evaluation compiles for itself and leaves
  nothing behind. The second compiles a copy that stays with the prepared source, and each function's bytecode joins it when some engine
  first calls the function in such an evaluation. Engines whose mode or `ProperTailCalls` differ do not share with one another.
- **What every evaluation has for itself.** Everything that running writes to or that belongs to a realm: globals, objects, shapes and
  property caches, template objects and regular expression objects, constant arrays, module records, environments and frames, and compiled
  code with its counters. Engines and realms that run one source can belong to parties that do not trust each other: what is shared holds
  nothing of any of them, and does not keep a released realm alive.
- **Memory.** A prepared source holds the text, a syntax tree without function bodies and the shared bytecode. So a source that is run once
  holds the tree alone. A body is parsed again when a function is first compiled, and not kept where the bytecode is; for several megabytes
  of page scripts expect the bytecode of what runs to take some megabytes per million characters run. Bytecode is not billed to
  `MaxAllocatedBytes`, whether shared or not, so no engine's bill depends on what ran before it. Nothing else refers to it: it is freed when
  the host and the engines that ran it drop it. There is no cache by text or name; a host that wants one keeps its own.
- **Giving memory back.** `PreparedSource.ReleaseReparsedBodies()` lets go of the shared bytecode,
  in every prepared source of the process, also those the host has dropped but functions in some engine still come from. Call it when the
  process should shrink: off screen, or near a memory limit. It may be called from any thread while engines run, takes no lock, waits for
  nothing, calls no host code, allocates nothing and does not throw. It collects nothing itself: the memory comes back with the next full
  garbage collection, blocking or not. Results, errors, bills and record logs stay the same. Later evaluations parse and compile again,
  which takes time and some stack, and keep the bytecode at once. Functions that engines already hold keep the bytecode they use. Bodies of
  functions that are inside a released one and not yet called stay as long as the engine that made them.

### A source that is a part of a document

An inline script of a page starts somewhere inside the page. Say where, and its positions are the page's:

```csharp
PreparedSource inline = PreparedSource.Script(text, "https://example.com/page.html", startLine: 12, startColumn: 9);
PreparedSource module = PreparedSource.Module(text, "https://example.com/page.html#1", startLine: 40, startColumn: 23,
    stackName: "https://example.com/page.html");
```

Line and column are 1-based and name the first character of the text; the column shifts the first line only. Positions in `err.stack`,
`CaptureStack`, reports, `Diagnostic`, `SourceText.GetPosition` and source map lookups are those the text would have with
`startLine - 1` line breaks and `startColumn - 1` spaces in front of it. Offsets and `SourceText.Text` stay those of the text
alone, and a report quotes its lines without the indent. Line numbers that `SourceText` takes and returns count from `FirstLine`.

A module's `stackName` is what stack traces, reports and the source map resolver use. Its id is still what the engine caches it
by, what resolving its imports is given and what `import.meta` hooks receive. Several modules may share a stack name; a source map
resolver, asked by name, then gives them one map.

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

- **Forgetting.** `engine.ForgetModules(ids)` (`JsRealm.ForgetModules` for another realm) drops modules from the cache, so the next import of each id asks the host again; see below.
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

### Forgetting modules

A host that reloads changed code forgets the old modules, replaces their source and imports them again:

```csharp
host.Add("app.js", newText);
engine.ForgetModules(["app.js"]);
JsValue ns = engine.EvaluateModule("app.js");
```

- **What was taken keeps working**: the namespace, functions, classes and bindings, `import.meta`, and the reports and stack traces
  of what they throw.
- **Importers stay bound.** A module that statically imports a forgotten one keeps the old one, evaluated or not; the same holds inside
  an import cycle. Forget the importers too, up to the modules imported from .NET, to rebind them and to let the old ones be
  collected. An `import()` evaluated afterwards asks the host again, in any module.
- **A module in flight** (loading, evaluating, waiting at a top-level `await`) can be forgotten: the import under way finishes with it and
  settles as it would have; a later import loads the id anew. Dependencies the load has yet to ask for are loaded as they are then. A
  request the host has not answered is not a module yet: forgetting its id does nothing, and the answer is loaded.
- **Calls.** It may be made from a host function while script runs, and on the engine's thread only. Unknown ids are ignored; the
  result is the number forgotten. It is also how to retry a module whose linking or evaluation failed.
- **Memory.** Once nothing refers to a forgotten module (the host's values, listeners it registered, objects made from its classes) it
  can be collected. The record log keeps the text or tree of each module loaded, up to its `MaxBytes`; a host that does not replay
  can pass `Log = new RecordLog(0)`.

## .NET objects in script

`JsRealm.Install(JsHostType)` creates a class for an exported type (the generator's `XJsBinding.JsType`; `JsExports.InstallAll(realm)` installs
every exported type of the assembly). `realm.Wrap(obj)` returns the script object for a .NET object: the same object each time, with the
members the type exports on its prototype. Only exported members exist in script; `Wrap` of an object whose class was not installed throws
`InvalidOperationException` that says what to install. `NewHostObject(target, prototype)` is the primitive underneath.
For classes that untrusted script can link together, see "Objects that hold their wrappers".

## Chains of wrappers and the collector

A realm finds the wrapper of a .NET object in a weak table, so that the wrapper lives exactly as long as the object. When what script put
on one wrapper leads, through references between your own .NET objects (a list object that refers to its element, say), to the object of
the next one, the .NET collector follows that chain of table entries one link per pass, with every thread stopped: quadratic in its
length. 6,000 links take seconds, 64,000 can be built in under a second and then take over 100 seconds, and no limit can intervene.

**If you run strangers' scripts and they can reach .NET objects of yours, turn this on:**

```csharp
var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { BoundWrapperChains = true } });
```

It covers every way of making a host object (`JsInterface.NewObject`, `NewHostObject`, `Wrap`, script subclasses). It is off by default,
and **while it is off such a script can stall your process this way.** For classes of your own you can also remove the cause instead:
`[JsExport(HoldsWrappers = true)]` makes each object hold its wrapper, with none of the costs below.

### How it works

- A wrapper is **changed** once it has a property, a private element or a `WeakMap` value of its own, another prototype, or serves as a
  prototype. Wrappers made by `NewHostObject`, or for a script subclass, count as changed from the start. Unchanged wrappers cannot be
  part of a chain and are never held.
- Up to 64 changed wrappers per engine are all weak.
- Beyond that they are taken in blocks of 8 neighbours, in the order they changed, and after each full collection each block is held
  strongly with probability 1/2. A wrapper held strongly cuts the chain, so a collection takes a number of passes that grows with the
  logarithm of the chain length. The draw cannot be observed or predicted by script.

The setting shortens these collections; it does not make long chains free. One full collection over a chain of 6,000 links took
0.01 to 1.2 s with it, against 5 to 13 s without. At 50,000 links it took 0.1 to 37 s, so a script that builds chains that long can
still stop the process for many seconds. These ranges come from heavily loaded 16-core machines (load from about 50 to over 200,
chains linked through properties, symbols, object graphs, prototypes, private fields, `WeakMap`, closures, accessors and host
functions); the higher figures are from the most loaded one, and an idle machine should be nearer the low end.

### What it costs

A wrapper is the same object for as long as its .NET object lives, held or not. What changes is **when a dropped object is freed**:

- An object that only its own wrapper leads to is freed within a few further full collections.
- **Dropped objects whose wrappers lead to each other must be weak at the same time. A large group is in practice not freed until the
  realm is released.** A test in the shape of a view library shows it: a page mounts and drops 50 trees of 1,000 elements, each element
  holding a record that refers to its parent's and siblings' records. Without the setting 2 elements were still alive at the end; with
  it 50,002, about 25 MB.
- **An engine that is dropped without `ReleaseWrappers` while an object wrapped in it lives on keeps what it held.** 20 engines, each
  sharing one object and having made 5,000 elements with a property each: without the setting none of the 100,000 elements stayed
  alive; with it 46,512 did.
- A `WeakRef` to a held wrapper is not found dead while the wrapper is held.
- The engine draws again only when it wraps an object or a wrapper first changes, so an idle engine keeps what it holds until then.
- The first change to each wrapper costs more: a loop that only creates wrappers and adds properties to them ran 2 to 5 times as long,
  about 1 to 2 microseconds more for each changed wrapper (indicative). Writes to properties a wrapper already has cost the same.

`ReleaseRealm` and `ReleaseWrappers` let go of everything held. The setting changes nothing a script computes, so it does not affect
recording or replay.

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

## What a call can throw

`Evaluate` and its relatives (`EvaluateModule`, `EvaluateAsyncBody`, `EvaluateCell`, `Call`, `GetProperty`, `SetProperty`, `RunJobs`,
`RunUntilIdle`, `Await`, their async forms, the `JsRealm` members that run script, `ScriptEngine.Replay`) throw these:

| Exception | What it means | What to do |
|---|---|---|
| `JsException` | The script failed: it threw, it does not parse, a module is missing, a promise was rejected or never settles. An exception of a host function that script did not catch is here too, with the original as `InnerException`. | Show `Report`. The engine is fine. |
| `JsLimitException` | A resource limit, `Terminate`, `Interrupt` or `InterruptKeepingJobs` ended the run; so did a job context hook that threw (`LimitKind.JobContext`). Script cannot catch it. | Show `Report`. The engine stays usable (not after `Terminate`); what the script had changed stays changed. |
| `OperationCanceledException` | The token was cancelled; it is noticed while script runs or a call waits. Also one a host function or callback threw. | As for any cancelled work. |
| `JsInternalException` (an `InvalidOperationException`) | A fault inside the engine or the TypeScript package: a bug in it. `InnerException` is the original. Script cannot catch it, except on two paths where it can get a catchable error for a fault: an engine operation that a host function calls on a `JsRealm` or object directly, and the replay of a run whose synthetic module factory failed. | Report the bug with `ToString()` of the exception and, when you have it, the record log. Discard the engine. |
| Any other `InvalidOperationException` | The host used the API wrongly (two threads at once, an operation that is not allowed here), or host code that is not a script function threw inside the call (see below); `InnerException` is what it threw. The message of the latter begins "Internal engine error", as it did before faults had a type of their own. | Fix the host code. |
| `ArgumentException` | An argument is null or of the wrong kind. | Fix the host code. |

**After an internal fault** the engine still accepts calls, but the run stopped part-way through an operation: what script had changed is
only partly changed, jobs may still be queued, and nothing about the engine's internal state is promised. `ScriptEngine.HasFaulted` is then
true, also when a host function caught the exception on its way out. Create a new engine as soon as you can.

One handler for all of it, the specific types first:

```csharp
try
{
    JsValue result = engine.Evaluate(source, "task.js", cancellationToken);
}
catch (JsException e)
{
    Show(e.Report!);                        // the script's error
}
catch (JsLimitException e)
{
    Show(e.Report!);                        // too long, too much memory, stopped
}
catch (OperationCanceledException)
{
    // cancelled
}
catch (JsInternalException e)
{
    LogBug(e);                              // e.InnerException is the original
}
finally
{
    if (engine.HasFaulted)
    {
        engine = CreateEngine();
    }
}
```

An `InvalidOperationException` or `ArgumentException` that this lets through is a mistake in the host.

**What host code throws is never a fault of the engine.** This covers the members of `IJsHost` and `IJsJobQueueHost`, a global factory and
`WhenReady` actions, `JsHostType` installers, `OnSettled` callbacks, synthetic module factories, `Dispatch`ed actions and callbacks posted to
the engine's `SynchronizationContext`, the structured clone host, the source map resolver, and in the TypeScript package the module sources,
the symbol provider, the extension and `OnDiagnostics`. A call made from inside a host function passes such an exception on unchanged, so
`catch (MyException)` there matches it; if nothing catches it, script sees it as any exception of a host function. An outermost call
throws it as an `InvalidOperationException` around the original. A host loader that throws is a failed import, as before.

Runtime exceptions:

- `OutOfMemoryException` in a run ends it as `JsLimitException` (`LimitKind.Memory`), also when a host function threw it.
- Script recursion that nears the end of the stack is a `RangeError` script can catch, or a limit. An
  `InsufficientExecutionStackException` that the engine did not turn into one of these is a fault like any other. A real stack overflow
  cannot be caught in .NET and ends the process.
- What a host function throws becomes an `Error` in script (see *Errors across the boundary*). `JsLimitException`,
  `OperationCanceledException` and `JsInternalException` are not converted: they end the run.
- Host code that the engine does not run for script (`ScriptEngineOptions.Configure`, `CreateGlobal` while the engine is constructed, the
  body of `RunWithBudget` outside script) throws to its caller unchanged.

`TypeScriptRunner` adds one type: `TypeScriptException`, for source that does not parse, type errors the options make fatal and source
that cannot be lowered. Its own faults are `JsInternalException`; a fault the checker meets inside one file is reported as a diagnostic.

## Threads, agents and workers

An engine runs one call at a time, on whichever thread entered it. A host that wants several agents (a window, dedicated and shared workers) creates **one `ScriptEngine` per agent, each on its own thread**, and they all run in parallel. Engines share no mutable static state (see [runtime.md](runtime.md), "Engines on several threads"); what they exchange goes through [structured clone](structured-clone.md): values are copied, and a `SharedArrayBuffer` is shared by reference to the same memory.

- **One thread inside at a time.** An engine is not thread-safe, but it is not tied to a thread either: an idle engine may be entered from any thread, one after another. Entering an entry call (`Evaluate`, `Call`, `RunJobs`, `GetProperty` and the rest) claims the engine with one interlocked compare-exchange until the outermost call returns. A second thread that enters while the first is inside (running script, or in a host function called from script) gets `InvalidOperationException` ("This ScriptEngine is in use on another thread...") before anything is touched. A host callback that calls back into the engine on the same thread is the normal re-entrant case. So a caller that resumes on another pool thread after `await engine.RunUntilIdleAsync()` (any multi-threaded `SynchronizationContext`) can simply make its next call; the host still has to serialize calls itself if several threads share one engine. `ScriptEngine.Rebind()` is kept for compatibility and only checks that no other thread is inside. The engine's thread-affine pieces (`Agent.Current`, the thread-static guards) are set on entry and cleared on exit, so nothing is bound to the previous thread. A host on a UI thread calls everything from that thread; its `SynchronizationContext` delivers host-task continuations through the engine's event loop as before.
- **Terminate and Interrupt.** `ScriptEngine.Terminate()`, `Interrupt()`, `InterruptKeepingJobs()`, `ClearInterrupt()` and `StopToken` may be used from any thread at any time. The running script stops at its next fuel check (every call, loop back-edge and long built-in; a refill happens at least every 4096 steps) and the entry call throws `JsLimitException` with `LimitKind.Terminated` and a report; script cannot catch it. A blocked `Atomics.wait` wakes at once. `Terminate` is permanent (`IsTerminated`; every later entry call throws the same limit, and the engine's wait-list entries are released), the right call for `worker.terminate()` or closing a window. `Interrupt` ends one run: the request is consumed when it fires, the engine stays usable, and a request made while the engine is idle ends the next run. Both are lock-free (an interlocked flag read at every refill), so they cost nothing on the normal path and cannot race with the run.
- **Which jobs survive which call.** The jobs are those in the engine's own queue (promise reactions, `await` continuations, finalization callbacks); work queued with `Dispatch` and the continuations of host tasks that the event loop has not started stay in every case, and a host that owns the queue (`IJsJobQueueHost`) decides about its own.

  | Call | Running work | Queued jobs | Rejections noted during the run | Engine afterwards |
  |---|---|---|---|---|
  | `Terminate()` | ends | dropped | forgotten | every entry call throws |
  | `Interrupt()` | ends | dropped | forgotten | usable |
  | `InterruptKeepingJobs()` | ends | **kept** | kept | usable |

  Other limits (fuel, wall clock, memory) and cancellation keep the queue.
- **Stopping one piece of work.** `InterruptKeepingJobs()` is for a host that limits the time of each piece of async work: it ends what is running, and the next `RunJobs` or event loop runs the rest. The exception is the one `Interrupt()` gives (`LimitKind.Terminated`, "Execution was interrupted by the host"). "What is running" is the job, or the script of the entry call when no job is; the promise it was to settle stays unsettled. A request noticed between two jobs ends the entry call without starting or losing the next, and one made while the engine is idle ends the next entry call before it runs anything, so such a host calls `ClearInterrupt()` before it starts unrelated work. It is not a watchdog's call: a chain of jobs that queue each other goes on at the next drain if the stopped job had queued the next one. When it and `Interrupt()` are pending together, the jobs are dropped.
- **Which work was ended.** With a job context hook, `JsLimitException.JobContext` is the context of the job that was running, or of the entry call when the limit was noticed outside a job.
- **Stopping runaway script.** The contract for a watchdog that sees no progress (a self-requeuing microtask chain, `while (true) {}` in a task or a microtask):
  1. `Interrupt()` from any thread makes the running entry call throw `JsLimitException` (`LimitKind.Terminated`, headline "Execution was interrupted by the host"); script cannot catch it. Stop checks are: every fuel refill, every job boundary of the engine's own queue, the start of every entry call (so each `RunJob` of a host-owned checkpoint), and long built-ins between pieces. A chain of tiny jobs is therefore noticed at the next job boundary.
  2. The queue afterwards (`Interrupt()`; see the table above): the jobs the engine's own queue still holds are dropped when a run ends in `Terminated` (work a host queued for the event loop with `Dispatch`, and the continuations of host tasks, are not: what the loop has not started stays queued for the next pump) (a browser's unresponsive-script kill), so the next checkpoint does not resume the chain, and rejections noted during the killed run are forgotten. A host that owns the queue (`IJsJobQueueHost`) holds the jobs itself and drops them itself after catching the limit.
  3. The engine afterwards: the request is consumed by the throw. `IsTerminated` stays false, promises settled before the stop keep their state, and the next entry call runs normally.
  4. A late request: an `Interrupt()` that arrives when no stop check follows (the run finished first, or the engine is idle) stays pending and ends the next entry call, once. `IsInterruptPending` tells, and `ClearInterrupt()` (any thread, returns whether one was pending) withdraws it; a host that cannot tell whether its watchdog raced calls `ClearInterrupt()` before it starts an unrelated task. `Terminate()` cannot be withdrawn.
  5. Replay: the recording writes a `Stop` event (see [record-log.md](record-log.md)) holding the number of the stop check that fired, and a replay, which no thread interrupts, throws the same limit at that check, so the log replays to the same stop and carries on with the next entry call.
- **Stopping a host function.** See *Long work in a host function* below.
- **Delivering events.** `ScriptEngine.Dispatch(Action)` queues work for the engine's thread from any thread (a timer fired, a message arrived); the action runs inside the event loop (`RunUntilIdle`, `Await`, and the async versions), outside any script, and may call script with `Call`. The loop returns when the engine is idle and no host work is pending, so a host that expects a later `Dispatch` holds `StartHostOperation()` (engine thread) and calls `HostOperation.Complete()` (any thread) when the work was dispatched or abandoned. A worker's message loop is therefore: wait for a message, `Deserialize` it, `Call` the script's handler, `RunUntilIdle`.
- **Blocking.** `IJsHost.CanBlock` is per engine: a window's host returns false (so `Atomics.wait` throws `TypeError` there, as in a browser) and a worker's host returns true. `Atomics.waitAsync` works in both.
- **Recording.** Each engine records its own log. A message delivered to a worker is logged as data: `JsRealm.Deserialize` remembers the bytes of the value it built, and when the host passes that value to a script callback the log holds the bytes (callback value kind 3, see [record-log.md](record-log.md)), so the worker replays alone without the sender. Pass each delivered message to one callback. An engine that shared a `SharedArrayBuffer` with another live agent (sent one, or received one) is marked not replayable, with the reason named.
- **Structured clone.** `ScriptEngine.Serialize`, `Deserialize`, `Clone` and `JsRealm.Deserialize`, with `StructuredCloneOptions` (transfer list, host hook, `AllowSharedMemory`, `MaxDepth`) and `IStructuredCloneHost` for platform objects; see [structured-clone.md](structured-clone.md).

## Long work in a host function

The engine cannot stop .NET code. A host function that may take long (a compiler, a codec) watches `ScriptEngine.StopToken`:

```csharp
engine.DefineGlobalFunction("compile", 1, (_, args) =>
{
    CancellationToken stop = engine.StopToken;   // on every call; any thread may read it and pass it on
    return Compile(args[0], stop);               // throws OperationCanceledException, or returns early: both are fine
});
```

- **What fires it.** `Terminate()`; `Interrupt()` and `InterruptKeepingJobs()`; the wall-clock limit of the current run or budget running out on the host clock, also while nothing in the engine is running; the cancellation token of the running evaluation or event loop.
- **What the function does then.** Return anything or throw anything; `stop.ThrowIfCancellationRequested()` is the natural way. It calls nothing on the engine. When it ends, the engine drops the result or exception and ends the run as it would have for that cause: `JsLimitException` with `LimitKind.Terminated` or `WallClock`, or `OperationCanceledException`. Script runs no further, not even a `catch` or `finally`. Once fired, the token stays the reason: a function that swallows the limit from a call back into script still ends the run.
- **Do not charge or call into script after it fired.** `ChargeSteps`, `ChargeMemory` and calls into the engine are stop checks of their own; a stop request that one of them finds inside a host function marks the record log not replayable, as before.
- **Which token.** Without a budget, one token lives as long as the engine, until it fires; a budget has one of its own. Read it on each call and do not keep it, and dispose what you register on it (`Register`, linked sources), or the registrations pile up. A budget inside a run has a token of its own, which also fires for whatever ends the run around it; its own wall clock running out leaves the outer token alone. An interrupt that was consumed and the cancellation of a finished evaluation are forgotten, so the next run reads a fresh token and the engine stays usable. After `Terminate()`, and after the engine's own wall-clock limit has passed, every token is already cancelled. A budget that the host function opens itself is its own to handle.
- **Interrupts that come late.** An `Interrupt()` with nothing running cancels the token and stays pending, as before; `ClearInterrupt()` withdraws it, and the next read gives a fresh token. While the engine is running, an interrupt that has already cancelled a token can no longer be withdrawn: `ClearInterrupt()` returns `false`.
- **Task-returning methods.** The token may be read before the method returns its task, after an `await`, or on a thread the method starts. When it fires before the task ends, script never sees the task's result or exception: if the run it was started in is still going on, it ends with the limit; otherwise the promise stays pending. A task that did not read the token is treated as before.
- **The host clock.** Once a token has been asked for, a timer reads `IJsHost.MonotonicMs` on its own thread, so that the token fires by the same clock that ends the run. A host clock of your own must allow that. An engine whose host never reads the token starts no timer and does no extra work.
- **Replay.** Reading the token is not recorded. A recorded run either replays to the same end or says that it cannot (`RecordLog.IsReplayable`), except in the cases listed under *What a replay does not follow* in [record-log.md](record-log.md).
  - A synchronous function ended by its token records one event at the end of the call (`HostStop`, see [record-log.md](record-log.md)). The replay performs what the function had done in the engine, ends with the same limit at that call and does not run the function, a platform member included.
  - The log is marked not replayable when the function had opened a budget, when a limit, a stop request or a cancellation cut short a call it made into the engine or a charge, and when a platform member runs after another one was ended by its token.
  - Asynchronous work that `Interrupt()` or `Terminate()` ended replays too: a stop found by the event loop stands between entry calls in the log.

## Limits and calls from host code

A run's wall clock, cancellation, `Interrupt()` and `Terminate()` also end a host function that calls into the engine in a loop: `Call`, `Construct`, `Evaluate`, `Get` and `Set`, made by a host function or by the continuation of a host task, look for them before they start, however little the script they run does. A call made from a hook the engine calls (`PromiseRejectionTracker`, `JobEnqueued`) is not repeated by a replay and marks the record log not replayable. The call throws `JsLimitException`; let it pass. A function that catches it and goes on marks the record log not replayable, unless a budget is open (then it runs again in a replay). Work that does not call into the engine is not looked at: watch `StopToken`, or call `ChargeSteps`.

A recorded run that ended this way replays to the same end (see *Limits met under a host call* in [record-log.md](record-log.md)), with the exceptions under *What a replay does not follow* there. Tracing has a work budget of its own; replay a long run with `ReplayOptions.Trace` off.

## Exceptions that pass through your functions

A run can end while script and .NET functions are nested in each other: at a limit, a cancellation, `Terminate` or `Interrupt`, or with an
exception nobody catches. A function of yours may catch what passes and throw it again. .NET keeps the dispatch of an exception on the
stack below every `catch` block that rethrows, so a chain of such blocks would use far more stack than the calls did.

So every call from .NET into the engine, and every .NET function reached from script, catches what is on its way out and throws the same
exception again from there. Each handler of yours then starts a few frames above the engine, however deep the throw started. The
exception object and its type are kept. Its .NET stack trace keeps the frames from the throw to the first of these points and those from
the last one outwards, joined by an "End of stack trace from previous location" line. **The frames between are lost**: keeping them would
make leaving a deep recursion cost time and memory that grow with the square of its depth. An exception that you throw a second time
(`throw e`) gets a new trace.

What this does not cover:

- Handlers in your own recursion, with no call into the engine between them, still add up: a function that walks a deep structure and
  rethrows at every step needs stack for that as any .NET code does.
- A handler and the logging it does run on the stack left where it is entered. The figures under "Stack for host functions" are about
  host code that script reaches, not about `catch` blocks that run while an exception unwinds, though those start with the dispatch of one
  exception below them and no more.

## Stack for host functions

Script decides how deeply it recurses before it calls into .NET, and a stack overflow ends a .NET process. So the engine keeps a reserve
free: host functions, accessors, constructors, platform members, guards and `IJsHost` members reached from script start with at least
the stack below, however script got there. Script that would leave less gets `RangeError: Maximum call stack size exceeded` (through
built-ins and other calls from .NET back into script), or continues in the interpreter, which uses no host stack (calls between script
functions).

| Stack of the thread | Free at a host call, default limits |
|---|---|
| 256 KiB | 64 KiB |
| 512 KiB | 192 KiB |
| 1 MiB | 400 KiB |
| 1.5 MiB | 512 KiB |
| 2 MiB and more | 1 MiB |

Threads between two rows have at least the figure of the smaller one.

**A .NET function that needs more stack than this can still overflow it and end the process.** The engine cannot know beforehand what a
.NET method will use. Either set `EngineLimits.HostStackReserve` or run that work on a thread of its own with a large stack.

`HostStackReserve` is the number of bytes to keep free. Left unset (`null`), it gives the table above. A value that is set is kept on any
thread large enough: a thread gives at most half of its stack to a value up to 512 KiB, and all but 256 KiB to a larger one, so that
script keeps a share and a host function can always be called from code that has not recursed. For a function that needs 1 MiB on a
thread of 1.5 MiB, set 1.25 MiB. A larger reserve leaves script less depth through built-ins.

The guarantee rests on the following.

- The size of a thread is what lies below the highest point at which the host has entered an engine on it, and the host enters with the
  reserve and 128 KiB free.
- A legacy platform handler may answer by reading another platform object through the engine, so that script, by choosing the objects,
  chooses how deep that goes. The reserve is checked before every handler call: where it is no longer free, script gets the `RangeError`,
  and the run's record log is marked not replayable. The handler's flags (`SupportsNamed`, `HasNamedSetter` and the others) are not calls
  of this kind: they are read once, when the interface is defined.
- `IJsHost.PromiseRejectionTracker` is checked the same way when it is called from inside itself: a tracker that rejects a further promise
  from what it reads in the reason is called again for that one. Where the reserve is no longer free, that call is not made and the
  `RangeError` is thrown into the rejecting call instead. The host is not told of that rejection; it stays unhandled, and is reported at
  the end of the entry call where the engine reports unhandled rejections. A tracker that does not call into the engine is told of every
  rejection.
- It covers the stack at the moment .NET code is reached, not what that code then does. A host function that recurses by itself, over a
  deeply nested value for example, is on its own. When it calls back into script, what is free is checked again there.

## Platform objects

A Web IDL binding generator (a DOM, a worker global scope) targets this layer instead of `[JsExport]`. It builds, per realm, the objects
Web IDL section 3.7 describes, with the receiver checks and error messages scripts see in a browser. Everything is in `Hosting/Platform/`;
the types are `JsBrand`, `JsHostObject`, `JsInterface`, `JsInterfaceDefinition`, `JsExtendedAttributes`, `JsLegacyPlatformHandler`, `JsPlatform`
and the members of `JsRealm` and `ScriptEngine` listed at the end. `tests/OneEcma.Tests/MiniDom/MiniDom.cs` is a complete example built only on
these (nodes, elements, a NodeList, an HTMLCollection, a dataset, custom elements, a Window global); read it with this section.

### Many attributes, made when first used

`JsInterface.Attribute` defines the property at once and makes its `get name` and `set name` functions when something first needs them:
a read, a write, `getOwnPropertyDescriptor`. For an interface with hundreds of attributes, where also the host's delegates cost memory
in every realm, give the names as one list and a factory:

```csharp
style.Attributes(CssNames, i => (
    declaration => Read(declaration, CssNames[i]),
    (declaration, value) => Write(declaration, CssNames[i], value)));
```

- To script this is the same as `Attribute(names[i], get, set, flags)` for each name in order: key order, descriptors, function names,
  brand checks and messages, and the same function objects at every later read.
- `factory(i)` runs once per realm, when a function of `names[i]` is first needed. `in`, `hasOwnProperty`, key listings, `delete`,
  `freeze` and `seal`, and a redefinition that replaces both functions do not run it.
- The list is kept and must not change; one instance can serve every realm. `flags` apply to all of them. A setter of `null` makes a
  read-only attribute.
- The factory only makes delegates. It must not use the realm, and it is not recorded, so it must give the same behavior each time,
  also in a replay. What it allocates is not counted. If it throws, the script gets the error, nothing is kept, and the next use runs it
  again.
- The allocation limit is charged at the definition, as for `Attribute` with a setter, whether or not the functions are ever made.

A legacy factory function (`Image`) can be made late too: `LegacyFactoryFunction(name, length, construct, exposeOnGlobal: false)`
writes no global, so the host can define it with `DefineDeferredData`.

### Many operations, made when first used

`JsInterface.Operation` makes the function object at once. Most operations of a realm are never touched, so a host with many can give
each group as lists of names and lengths, with a factory for the implementations:

```csharp
static readonly string[] NodeNames = ["appendChild", "removeChild", "contains"];
static readonly int[] NodeLengths = [1, 1, 1];
static readonly Func<int, JsPlatformOperation> NodeOperations = index => index switch
{
    0 => (self, args) => Append(self, args),
    1 => (self, args) => Remove(self, args),
    _ => (self, args) => Contains(self, args),
};

// In each realm.
node.Operations(NodeNames, NodeLengths, NodeOperations);
```

- To script this is the same as `Operation(names[i], lengths[i], factory(i), flags)` for each name in order: key order, descriptors,
  function names and lengths, `toString`, brand checks and messages, and the same function object at every read. The functions are of the
  interface's realm and its own `Function.prototype`, whatever script has changed meanwhile.
- The function is made when the property's value is first needed, or when the object's keys are listed or it is changed. Unforgeable
  operations and those of a [Global] interface are properties of instances, so theirs are made at once.
- `factory(i)` runs at the first call on an instance, once per realm: not for reading the function, and not for an illegal invocation.
  It only makes the delegate. It must not use the realm (an operation that needs it has `self.Interface`), and it is not recorded, so
  it must give the same behavior every time, also in a replay. If it throws or gives `null`, that call throws (with `ReturnsPromise`,
  rejects) and the next one asks again.
- The lists are kept and must not change; they and the factory can serve every realm. `flags` apply to all of them: for operations with
  other flags call again, in declaration order.
- Nothing is returned. A host that needs a function object reads the property.
- The allocation limit is charged at the definition, as for `Operation`.

### Interfaces made when first needed

A window has hundreds of interfaces and a page uses a few. `realm.DefineDeferredData(target, name, attributes, create)` (or a symbol or
string `JsValue` as the key) defines a data property whose value `create(realm)` makes at the first read or `getOwnPropertyDescriptor`.

- Until then `in`, `hasOwnProperty`, key listings and their order, `defineProperty` of attributes alone and `freeze` see an ordinary data
  property and do not make the value. A write or `delete` that comes first means it is never made.
- Spread, `Object.assign` and `JSON.stringify` make only the enumerable values, which they read. Through a `Proxy`, anything that asks
  for a property's descriptor, `Object.keys` included, makes the value.
- The value is made once. `create` may define interfaces (with `ExposeOnGlobal = false`), call `GetInterface` and `PrototypeFor`, and
  read other deferred properties. Reading its own property is a `TypeError`.
- If `create` throws, the reader gets the error, the interfaces and deferred values made during the attempt are taken back, and the next
  read tries again. Other things the delegate changed stay changed.
- What it allocates counts against the limits of the script that caused it; nothing is counted when .NET causes it and no script runs.
- It is not recorded: a replay runs it again, as it does `Configure`. Define deferred properties in `Configure`, a global factory, another
  `create`, a platform member or a function made with `runAgainInReplay`; elsewhere the log is marked not replayable.
- `JsRealm.TryGetData` answers false for a value that is not made yet, and error reports never make one.

A host with many of them can define them from one list, `DefineDeferredData(target, names, attributes, create)`, where
`create(realm, index)` makes the value of `names[index]`:

```csharp
static readonly string[] InterfaceNames = ["EventTarget", "Node", "Element"];

realm.DefineDeferredData(realm.GlobalThisValue, InterfaceNames, JsAttributes.Writable | JsAttributes.Configurable,
    (r, index) => Make(r, InterfaceNames[index]));
```

It is the same as one call per name in order, everything above included, but a property that is never read costs the realm no object of
its own. The list is kept and must not change. `attributes` apply to all; if a definition fails, those before it stay.

For interfaces with a parent chain, keep one object per realm that script never sees, with a deferred property per interface. The global
property reads it, and so does the host's .NET code, so an interface is always built inside a `create` (all or nothing), and script
replacing `Element` does not take it away from the host:

```csharp
sealed class Dom
{
    static readonly (string Name, string? Parent)[] All = [("EventTarget", null), ("Node", "EventTarget"), ("Element", "Node")];
    readonly Dictionary<string, JsBrand> brands = All.ToDictionary(i => i.Name, i => new JsBrand(i.Name));
    readonly ConditionalWeakTable<JsRealm, JsObject> holders = new();

    public void Install(JsRealm realm)
    {
        JsObject holder = realm.NewObject();
        holders.Add(realm, holder);
        foreach (var (name, parent) in All)
        {
            realm.DefineDeferredData(holder, name, JsAttributes.All, r => Build(r, name, parent));
            realm.DefineDeferredData(realm.GlobalThisValue, name, JsAttributes.Writable | JsAttributes.Configurable,
                r => r.Get(holder, name));
        }
    }

    // For wrapping an instance, and before PrototypeFor.
    public JsInterface Interface(JsRealm realm, string name)
    {
        if (realm.GetInterface(brands[name]) is { } built)
        {
            return built;
        }

        holders.TryGetValue(realm, out JsObject? holder);
        realm.Get(holder!, name);
        return realm.GetInterface(brands[name])!;
    }

    JsValue Build(JsRealm r, string name, string? parent)
    {
        if (r.GetInterface(brands[name]) is { } made)
        {
            return JsValue.FromObject(made.Constructor);
        }

        JsInterface i = r.DefineInterface(new JsInterfaceDefinition(name, brands[name])
        {
            ExposeOnGlobal = false,
            Parent = parent is null ? null : Interface(r, parent),
        });
        // i.Operation(...), i.Attribute(...)
        return JsValue.FromObject(i.Constructor);
    }
}
```

- To wrap an instance: `Interface(realm, "Element").NewObject(element)`.
- **`PrototypeFor(newTarget)` does not build an interface in another realm.** If `newTarget` has no `prototype` object and comes from a
  realm that has not built the interface, you get this realm's prototype, without an error. Call
  `Interface(realm.RealmOf(newTarget), "Element")` first.
- `JsRealm.Get` is not available while a global factory runs. Define the interfaces the factory itself needs (the global's own chain)
  directly with `DefineInterface`, parents first; `Build` then finds them.

### Keeping wrappers yourself

A realm remembers the wrapper of each target in a weak table. A host with very many objects (a DOM with a node for every element) may keep the
wrapper itself, in a field of the node, and save the table entry: `iface.NewObject(node, newTarget, remember: false)`. The default is to remember.
The object behaves the same in script; what changes is that the engine holds no link from the target to it, so this becomes the host's job:

- **One object per target.** Look at what you kept before you create. Wherever the target goes back to script (a result, an argument of a
  callback, an event's `target`), pass that object. `TryGetWrapper` returns false, `GetWrapper` runs its factory on every call (so the factory must
  return the kept object) and `Wrap` knows nothing of it.
- **One per realm.** Key what you keep by `JsRealm` if several realms see the same targets and each needs its own prototype chain, as the table
  does. Sharing one object between realms is now your choice.
- **Replay.** A replay runs your members again in another engine, and reports are explained by a replay. It needs its own wrappers: keyed by
  `JsRealm`, or kept on a model that `Configure` builds anew. A wrapper of the recording engine handed to the replay makes it differ or diverge.
  Keep and create the same way in both, so that `===` answers alike.
- **Lifetime.** Keep the object as long as script could see it again: added properties live on it, and a weak reference would lose them. A wrapper
  keeps its realm, and with it the engine, alive. So drop what you keep for a realm when you release it, and for targets that outlive the engine
  when you are done with it: `ReleaseRealm` and `ReleaseWrappers` cannot reach what you hold.

`Wrap` of an installed `[JsExport]` type would make a second object for a target it cannot find, so the two do not mix in one realm: `NewObject` with
`remember: false` for a target of an installed type, and `Install` of a type that covers such a target, throw `InvalidOperationException`. A realm
that does not have the type installed refuses to `Wrap` it, as before, and another realm that does makes its own object, as for any target.
Structured cloning, the conversion of arguments (`TryGetTarget<T>`, `RequireInstance`), error reports and the memory limit do not use the table.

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

The message of the wrong-receiver error is exactly `Illegal invocation` by default, as in Chrome; the interface and member are in the report. A host that wants them in `err.message` sets
`ScriptEngineOptions.DetailedIllegalInvocation` (and `ReplayOptions.DetailedIllegalInvocation` for a replay): `Illegal invocation: Node.prototype.appendChild called on an object that is not a Node`
(a primitive receiver reads `called on 5, which is not a Node`). `JsPlatform.IllegalInvocation(interface, member, this, detailed)` makes the same error for hand-written bindings.

### Members that return promises

Web IDL makes an exception in a promise-returning operation, or in the getter of a promise-typed attribute, a rejected promise rather than a
throw (3.7.6, 3.7.7). The engine cannot know a member's type, so say it with `JsExtendedAttributes.ReturnsPromise`:

```csharp
blob.Operation("arrayBuffer", 0, (self, a) => ReadAll(self), JsExtendedAttributes.ReturnsPromise);
fontFace.Attribute("loaded", self => LoadedPromise(self), flags: JsExtendedAttributes.ReturnsPromise);
```

The wrong `this`, argument errors and anything else the implementation throws, a .NET exception included, reject a promise of the function's
realm with the same error, `message`, `stack` and report as the throw would have had. An unhandled rejection is treated like any other. On
success the implementation returns the promise itself. Setters still throw, `[LegacyLenientThis]` still gives `undefined`, and resource limits
and cancellation still end the run. `StaticOperation`, `StaticAttribute` and a namespace's `Operation` and `Attribute` take the flag too.
Nothing about it is in the record log: the log holds the throw, and a replay makes the same promise.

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

### Async iterables (Web IDL 3.7.10)

`iface.AsyncIterable(new JsAsyncIterableDefinition(next) { Initialize, Return, IsPair, Length })` defines `values` and `@@asyncIterator`
(`async iterable<V>`), or `keys`, `values`, `entries` with `@@asyncIterator` = `entries` (`async iterable<K, V>`, `IsPair`). There is no `forEach`.

- `Initialize(self, args)` is the initialization steps: it gets the call's arguments (`values(optional options)`), converts them, may throw a TypeError
  (which makes `values()` throw), and returns the iterator's state object.
- `next(self, state)` returns a `Task<JsAsyncItem>`: `JsAsyncItem.Of(value)`, `Of(key, value)` or `End`. A faulted task or a thrown `JsException`
  rejects the promise of `next()` and finishes the iterator (a .NET exception arrives as an `Error` naming the .NET type).
- `Return(self, state, reason)` is the asynchronous iterator return steps. It runs once, on `return()` of an unfinished iterator; `return(x)` then
  fulfils with `{ value: x, done: true }`.
- The iterator prototype is `%X AsyncIterator%` (tag `X AsyncIterator`, inheriting `%AsyncIteratorPrototype%`) with `next` and `return`. Calls on one
  iterator wait for the call before (the spec's ongoing promise), so `Promise.all([it.next(), it.next()])` yields items in order. A receiver that is not the
  iterator gives a rejected promise, not a throw.
- The steps run through `JsMarshal.FromTask`: each call is a recorded host call, so replay and the report's .NET frames work as for any async host method.
  The host's task continues on the engine's thread.

### Callback interfaces and callback functions (3.2.18, 3.2.19, 3.12)

`JsCallbacks.ToFunction(realm, value, member, signature, argumentPath, conversion)` and `JsCallbacks.ToInterface(realm, value, operation, member, signature, argumentPath, conversion)`
convert an argument and return a `JsCallback` (or `null`). `JsCallbackConversion.Nullable` lets `null`/`undefined` through; `TreatNonObjectAsNull` is
[LegacyTreatNonObjectAsNull] (any non-callable value gives `null`, as for `onclick = 5`). A value that does not convert throws a TypeError whose report names the
member, the argument path and what was passed (`pass a function, or an object such as { handleEvent(...) { ... } }`).

- `callback.Invoke(thisArg, args)` is "invoke a callback function" / "call a user object's operation" with rethrow behavior: a callable value is called with
  `thisArg`; an object has its operation read at *call* time (so a method added after registration works), is the receiver, and a missing or non-callable
  operation is a TypeError `callback.handleEvent is not a function` with a report naming the member it was passed to.
- The TypeError for calling, or reading the operation of, a revoked proxy is of the current realm (see [Realms](#realms)): between entry
  calls that of the `JsRealm` used, inside a host function that of the running function. Web IDL makes it the object's own realm,
  which for a revoked proxy `RealmOf` cannot say (it throws, as ECMA-262 GetFunctionRealm does). `realm.RealmOfProxy(object)` is the realm the proxy was made
  in, before and after it is revoked. It is `null` for anything else, and once that realm is released (the proxy does not keep it): then treat the
  callback as one of a discarded document, or call it in the realm it was given in. When there is a realm, use it: between entry calls as `made.Call(callback.Value, thisArg, args)` for a callable proxy, or
  `made.Get(callback.ScriptObject, operation)` for one that is not; inside a host function through `made`'s own `Reflect.apply` or `Reflect.get`.
- `callback.TryInvoke(thisArg, args, out result, out error)` is the "report" behavior (DOM's inner invoke): a script exception comes back in `error` for
  the host to report and go on. Limits and cancellation still escape.
- `callback.IsSameCallback(other)` compares the script objects (`removeEventListener`). Calls are made with `JsRealm.Call`, so they are recorded.
- `realm.DefineCallbackInterface(name, constants)` defines the interface object of a callback interface with constants (`NodeFilter`): a function with `length` 0, the
  constants, no `prototype`; calling it throws `Illegal constructor`, `new` says `NodeFilter is not a constructor`.

### Namespaces (3.13)

`realm.DefineNamespace(name)` makes a plain object with `[[Prototype]]` `Object.prototype` and `@@toStringTag` = the name `{ configurable }`, defined on the global
(`{ writable, configurable }`). Members, from `JsNamespace`: `Operation` (`{ writable, enumerable, configurable }`, no receiver check, so `const { log } = console`
works), `Attribute` (read-only accessor, `get name`) and `Constant`. Partial namespaces add members later; `realm.GetNamespace(name)` finds one. Calls are recorded
as `Name.member`.

### Legacy factory functions (3.8)

`iface.LegacyFactoryFunction(name, length, construct)` defines `new Image()`-style functions: `prototype` is the interface prototype object (non-writable,
non-enumerable, non-configurable), the global property is `{ writable, configurable }`, calling without `new` throws `Class constructor Image cannot be invoked without 'new'`,
and `construct(args, newTarget)` uses `iface.NewObject(target, newTarget)` so a script subclass works. As with interface constructors, the steps are not recorded.

### Legacy platform objects

An interface with indexed or named properties passes a `JsLegacyPlatformHandler` as `LegacyHandler`; its instances are `JsLegacyHostObject`s,
native exotic objects (not proxies) implementing 3.9.1 to 3.9.6: [[GetOwnProperty]], [[Set]], [[DefineOwnProperty]], [[Delete]],
[[PreventExtensions]] (always false) and [[OwnPropertyKeys]] (indices, visible names, own strings, own symbols), with the named property
visibility algorithm of 3.9.7 (own properties and, unless `OverrideBuiltIns`, prototype properties hide a name), `UnenumerableNamed`, and the
`creating` flag for setters. Override only what the interface has: `SupportsIndexed`/`IndexedLength`/`TryGetIndexed`/`HasIndexedSetter`/`SetIndexed`,
`SupportsNamed`/`TryGetNamed`/`GetSupportedNames`/`HasNamedSetter`/`SetNamed`/`HasNamedDeleter`/`DeleteNamed`. Sparse indices override `IsSupportedIndex` and
`GetSupportedIndices`. The flags are read once when an object is created.

The walk of 3.9.7 up the prototype chain costs one unit of fuel per object, so fuel, the wall clock and cancellation reach it. A platform object
below that supports the name hides it without being asked whether it shows the name itself: it either has the property or does not show it
because something further down has it. That keeps a lookup linear in the length of the chain. The same holds through a window proxy, and through
a `Proxy` whose handler has no `getOwnPropertyDescriptor` or `getPrototypeOf` trap. A proxy with either trap is asked as the standard's steps
ask it, which can be twice as often with each further object. A report or a traced replay runs no script to preview a platform object: there a
proxy below it counts as having the name.

Performance: an object whose interface supports only indexed properties behaves like an ordinary object for every identifier-named key (inline
caches apply), and `list[i]` and `list[i] = v` with a number go straight to the handler without building a key string; named support turns off
the inline caches for that object, because a name can shadow or be shadowed. An unsupported index falls back to the ordinary algorithm, so the
prototype chain still answers. Handler answers are not written to the record log: they must come from state that script changes only through
recorded calls. A .NET exception in a handler becomes an `Error` naming the interface and hook.

### `document.all`: `IsHtmlDda` and `LegacyCaller`

Two options of `JsInterfaceDefinition` make an `HTMLAllCollection`, next to the `LegacyHandler` that answers `all[0]` and `all["id"]`:

```csharp
var all = realm.DefineInterface(new JsInterfaceDefinition("HTMLAllCollection", new JsBrand("HTMLAllCollection"))
{
    LegacyHandler = new AllHandler(),
    IsHtmlDda = true,                                    // the [[IsHTMLDDA]] internal slot
    LegacyCaller = (self, args) => NamedOrIndexed(self, args), // all("id")
});
```

`IsHtmlDda` gives the instances the `[[IsHTMLDDA]]` internal slot (ECMA-262 B.3.6). Three operations change: `typeof` gives `"undefined"`,
conversion to boolean gives `false` (`!`, `if`, `&&`, `||`, `?:`, loops, `filter(Boolean)`), and `==` / `!=` treat the object as equal to `null`
and `undefined`. Nothing else does: `===`, `switch`, `??`, `?.`, default parameters, destructuring defaults and property access see an ordinary
object.

`LegacyCaller` is the Web IDL legacy caller operation: the instances are callable. The delegate receives the object that was called, whatever
`this` the call had, so there is no brand check to make. Calls are written to the record log and replayed like operation calls. The instances are
not constructors, and their prototype chain stays the interface's, so `all.call` is `undefined` while `Function.prototype.call.call(all, …)`
works. Without `IsHtmlDda`, `typeof` gives `"function"` for them.

Both options apply to the instances of the interface that sets them, not to instances of interfaces that inherit from it.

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

The named properties object shows a supported name unless an object above it on the prototype chain has an own property of that name
(`EventTarget.prototype`, `Object.prototype`), or always with `OverrideBuiltIns`. Own properties of the global object and of the prototypes below
it do not hide the name there: after `var main = 1`, `main` is 1 and `Window.prototype.main` is still the element with that id. This follows what
browsers do and the web-platform tests expect; the text of Web IDL 3.7.4.1 runs the named property visibility algorithm from the global object,
which would hide such a name.

The record log and replay need the same factory: it is part of the world the host rebuilds, like `Configure`. Creating a realm with a factory is a
recorded operation: made inside a host function, the replay runs that function again and calls the factory it passes; made between entry calls, the
replay calls `ReplayOptions.CreateGlobal`. Constructors, `[LegacyFactoryFunction]` functions, operations, attributes and the questions the engine asks a
legacy handler are recorded host calls that a replay runs again (see `record-log.md`, "Platform members"), so a run over a page's DOM replays with the
same values and the same report.

#### Order of work around the global

The contract a Window-like host can rely on:

1. **The factory runs first**, while the realm has only `Object.prototype`, `Function.prototype` and `Array.prototype`. It may make plain objects, functions
   (`NewFunction`, `NewConstructor`), interfaces (`DefineInterface`, with their members and prototype chains: `Window.prototype` -> `EventTarget.prototype`
   -> `Object.prototype`), and may define properties (`DefineData`, `DefineAccessor`); these are host code and are never logged. It returns the global object.
   Defining the interfaces inside the factory works: their global properties appear when the realm is complete.
2. **Work that needs the global or a built-in goes in `JsRealm.WhenReady(action)`.** The actions run in order once the realm is complete, before the
   first script. Called after that, `WhenReady` runs the action at once.
3. **Built-ins are created lazily afterwards**, the first time a script (or the host) reaches `Map`, `Promise`, `Reflect`, and so on; the host's own
   properties win over a built-in of the same name.

Inside the factory, `Get`, `Evaluate`, `Call`, `Construct`, `NewError`, `NewErrorObject`, `WellKnownSymbol`, the buffer constructors (`NewArrayBuffer`, `NewTypedArray`,
`NewDataView`, ...) and `NewBackingMap`/`NewBackingSet` throw `InvalidOperationException` saying to wait for `WhenReady`; they do not fail inside the engine.

```csharp
var engine = new ScriptEngine(new ScriptEngineOptions
{
    CreateGlobal = realm =>
    {
        JsInterface eventTarget = realm.DefineInterface(new JsInterfaceDefinition("EventTarget", EventTargetBrand) { Constructor = ... });
        JsInterface window = realm.DefineInterface(new JsInterfaceDefinition("Window", WindowBrand) { Parent = eventTarget, IsGlobal = true });
        realm.WhenReady(() => realm.DefineData(realm.Global, "crypto", JsValue.FromObject(MakeCrypto(realm))));   // uses Map, errors, buffers
        return window.NewObject(new BrowserWindow());
    },
});
```

### Unforgeable members

`[LegacyUnforgeable]` members (`JsExtendedAttributes.Unforgeable`) are own, non-configurable properties of each instance, and the instance of a derived
interface gets those of every inherited interface too (Web IDL 3.7.3, 3.8), base interface first, then its own: for `Event` with an unforgeable
`isTrusted` and a derived `MouseEvent`, `Object.getOwnPropertyNames(new MouseEvent('x'))` is `["isTrusted"]`. A derived interface that defines the same name replaces
the inherited one. Each interface shares one function object per realm among its instances.

### Several realms

Realms share one thread, one job queue and one set of limits, and values cross freely. A brand is realm-independent, so a method of one realm works
on another realm's objects and a `TypeError` is thrown in the realm of the function. Each `JsRealm` has its own wrapper cache: `realm.GetWrapper(target,
create)` returns the platform object that stands for a .NET object in that realm, creating it with the realm's interface the first time, so one .NET
object has one script object per realm, each with its own prototype chain (`TryGetWrapper`, `NewObject` and `NewHostObject` fill the cache; see *Keeping wrappers yourself*). The
host owns the policy (which realm sees which object, access checks between them). `realm.RealmOf(function)` is GetFunctionRealm for `new.target`.

### WindowProxy

`realm.NewWindowProxy(window)` makes the exotic object of HTML 7.2.2 (same-origin behavior): every internal method forwards to the window it
currently stands for, [[PreventExtensions]] fails and the prototype is immutable. `realm.SetGlobalThisValue(proxy)` makes it the realm's
[[GlobalThisValue]] (`globalThis`, top-level `this`, sloppy-mode `this`), while name lookup still uses the window. `JsRealm.SetWindowProxyTarget(proxy, window)`
swaps the window (a navigation) and the proxy keeps its identity. Brand checks see through the proxy. The design, and what a browser still has to add (cross-origin
behavior, the security check of 3.7.6/3.7.7, frames as indexed properties), is in [window-proxy.md](window-proxy.md).

`realm.GuardWindowProxy(proxy, standIn)` restricts a proxy for documents that share an engine and may stop being same origin-domain (`document.domain`). `standIn(realm)` is asked at every internal method and every brand check made by code whose current realm is not the window's own: null lets the access through, another object takes the window's place for it, so that realm sees the same proxy with the stand-in's properties and refusals. A guard that throws refuses the access; to refuse with an error of the asking realm, such as a `SecurityError` `DOMException`, throw a `JsException` holding it. `ObserveWindowProxy` hears nothing of a refused access. Restrict `location` the same way, with a proxy made over the location object. The guard covers the proxy only: a host must not hand the window, or another object of its realm, to a realm it turns away. It does not make documents of different origins safe to put in one engine by itself.

### Added members

`JsHostObject` is no longer sealed and has `Brand` and `Interface`. `JsRealm` gained `DefineInterface`, `GetInterface`, `GetWrapper`, `TryGetWrapper`,
`RealmOf`, `SetPrototypeOf`, `IsConstructor`, `GlobalThisValue`, `SetGlobalThisValue`, `NewWindowProxy`, `SetWindowProxyTarget` and `GetWindowProxyTarget`;
`DefineNamespace`, `GetNamespace`, `DefineCallbackInterface` and `DefineDeferredData`; `JsInterface` gained `LegacyFactoryFunction` and `AsyncIterable`;
`ScriptEngine` gained `CreateRealm(JsGlobalFactory)`; `ScriptEngineOptions` and `ReplayOptions` gained `CreateGlobal`.

## Limits

Script that calls a host function spends fuel for the call like any other call; a loop that calls .NET is bounded by the step limit.
`NewObject(prototype)`, `NewArray` and host-object creation are charged to the memory limit. A script callback invoked from .NET runs
under the same limits and can end the run with `JsLimitException`. The time and cost of the .NET code itself is the host's to bound.

A long-lived engine gives each piece of work its own budget with `ScriptEngine.RunWithBudget` (or `RunWithBudgetAsync`); see
[runtime.md](runtime.md), "Budgets per host entry".

A host that does work or holds memory for a script (an interpreter for another language, a native codec) counts it against the same budget with `ScriptEngine.ChargeSteps`, `ChargeMemory` and `ReleaseMemory`, from a host function or between calls. Charge before doing the work or allocating. Going over throws `JsLimitException`, which script cannot catch. `ReleaseMemory` gives back only what `ChargeMemory` charged in the current allocation count.

- **Release in the budget that was charged.** The engine does not track which charge a release belongs to: releasing outside a fresh budget what was charged inside it lowers the outer count, and lets the host then hold more than the limit.
- **Host tasks.** A limit reached in a method that returns a task ends the run, before or after an `await`; script cannot catch it. After an `await` it is thrown by the call that runs the continuation. It ends a run once: a limit from a task whose run a limit has already ended, or whose budget has closed, is dropped, and the promise stays pending. A `Terminated` stop (`Interrupt`, `Terminate`) is never dropped: it ends the run that is going on. A host that wraps the limit in an exception of its own makes it catchable for script. A continuation that charges must run on the engine's thread (no `ConfigureAwait(false)`).
- **Between calls.** A charge that fails between calls throws to the host; in a replay it leaves `ReplayResult.Limit` null.
- **How often a charge looks.** The wall clock, cancellation and `Terminate` are looked at about every 4,096 steps spent or 1 MiB charged, not at every charge.

## Errors made by host code

- **Specific types.** `realm.NewError(kind, message)` makes the error object, `realm.NewException(kind, message)` the exception to throw from a host function.
- **Platform errors (`DOMException`).** `realm.NewErrorObject(prototype, name, message)` makes an error object whose prototype is yours (it should inherit `Error.prototype`), with an own non-enumerable `message` and a `stack` captured now as a native error's is: the script frames that are running, without the host function. `name` is the first word of the stack (`AbortError: message`) and the kind of a report; put `name` and `code` on the prototype as accessors, or define them on the result. Throw it with `throw new JsException(JsValue.FromObject(error))`.
- **`CaptureStack`.** `engine.CaptureStack(maxFrames = 10, applySourceMaps = true)` (also on `JsRealm`) returns a `CapturedTrace`: `Frames` (`StackFrameInfo`, innermost first, async frames flagged) and `Text` in V8's format. `Format(header)` gives the whole `stack` text. Called inside a host function it shows who called it; the host function's own frame is left out. `StackFrameInfo.Realm` is the `JsRealm` of the function running in a frame; it is null for a .NET frame, for a released realm, and in the frames of a report. To ask only whether script is on the stack, read `engine.IsScriptRunning`: it allocates nothing, is no entry into the engine (nothing is recorded and no pending stop is taken) and, like other calls, refuses while another thread is inside the engine.
- **Across host tasks.** A host function that returns a `Task` carries an `AsyncStackContext` through the host method's `await`s, so a callback into script made after an `await` shows `at async caller (file:line:col)` frames in `err.stack` and in the report. A host that uses its own queue calls `engine.CaptureAsyncContext()` when it queues work and wraps the callback: `using (AsyncStackContext.Enter(ctx)) engine.Call(fn, …);`. The reverse direction (.NET awaiting a script promise with `AwaitAsync`, then calling script again) uses the same context. See `stack-traces.md`.
- **Source maps.** `engine.UseStackSourceMaps(name => map)` makes `err.stack` and `CaptureStack` print original positions; the default stack is V8's text for the generated code.
- **Boundary errors** keep their form: `<Member>: argument '<path>' must be <expected>, got <actual>`, naming the member, the argument path (`options.items[2].price`) and the types, with the script location in the report.

## Compiling strings: `EnsureCanCompileStrings`

`IJsHost.EnsureCanCompileStrings(CompileStringsRequest)` is HostEnsureCanCompileStrings (ECMA-262 19.2.1.2, 20.2.1.1.1) for a content security policy. It is asked before direct and indirect `eval` and before `Function`, `GeneratorFunction`, `AsyncFunction` and `AsyncGeneratorFunction` compile a string, with the kind, the parameter strings, the body, the whole code text and the arguments as the script passed them (for trusted-types checks).

A host with code-like objects (`TrustedScript`) implements `IJsHost.GetCodeForEval` (HostGetCodeForEval, ECMA-262 19.2.1.3). It is asked for the
object given to `eval`, and for each object among the arguments of the four function constructors. The order for a constructor is that of
CreateDynamicFunction: for each parameter left to right, then the body, the host is asked and, if it returns null or the argument is not an object,
ToString runs; `EnsureCanCompileStrings` follows, then parsing. The `toString` of a claimed object is never called. A run in which the host claimed
an object cannot be replayed.

 Return null to allow. Return a text to refuse: the call throws `EvalError: Code generation from strings disallowed for this context` (V8's text), and the report adds the label "`eval` is not allowed to compile a string here", the note `refused by the host's code-generation policy: <your text>` and a help line. Throw a `JsException` instead to refuse with another error. The refusal is recorded (`Csp`); allowances cost nothing in the log.

## What changed in other types

`JsValue` gained `AsBoolean`, `AsBigInt`, `AsSymbol`, and `AsString`/`FromSymbol` became public. `JsException` has a public constructor.
`StackFrameInfo` gained `IsHost` and `HostLine`. `ScriptEngine` is `partial`; its new members live in `Hosting/`.
`LimitKind` gained `Terminated`; `ScriptEngine` gained `Rebind`, `Terminate`, `Interrupt`, `IsTerminated`, `Dispatch`, `StartHostOperation`, `Serialize`, `Deserialize` and `Clone`; `JsRealm` is `partial` and gained `Deserialize`.

Added for web hosts (all additive): `ModuleLoadRequest`, `ModuleReferrerKind`, `IJsHost.HostLoadImportedModule`, `SupportedImportAttributes`, `GetImportMetaProperties`, `EnsureCanCompileStrings` (default members, also virtual on `DefaultHost`; `ResolveModule` now has a default that finds nothing), `CompileStringsRequest`, `CompileStringsKind`, `ScriptEngine.ImportModule`, `EvaluateModuleAsync`, `RunHostCompletions`, `CaptureStack`, `CaptureAsyncContext`, `UseStackSourceMaps`, `JsRealm.NewException`, `NewErrorObject`, `CaptureStack`, `CapturedTrace`, `AsyncStackContext`, `AsyncStackScope` and `StackFrameInfo.Original`.
