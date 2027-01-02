# Changelog

All notable changes are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- `StackFrameInfo.Realm`: the `JsRealm` of the function running in a stack frame, so a host can tell which of its realms called it.
- `PreparedSource.Script` and `PreparedSource.Module` overloads that take the line and column at which the text starts in a larger
  document, such as an inline script of a page; reports, stack traces and diagnostics then show document positions, and no padding
  is needed. The module overload also takes a name for stack traces apart from the module's id.
- `SourceText.FirstLine` and `SourceText.FirstColumn`.
- `JsObject.IsProxy` and `JsObject.IsRevokedProxy`: whether an object is a Proxy exotic object (ECMA-262 10.5), told without
  calling a trap. A window proxy is not one.

### Changed

- `JSON.parse` of documents whose objects repeat their member names, and `JSON.stringify` of plain objects and arrays, cost
  less. What is billed against the limits has not changed.
- Reading an inherited or absent property costs less: most such names are told apart from an object's own keys without
  walking them.
- A function call costs less where it runs in compiled code or is made by a built-in: whether the thread's stack has room for it
  is mostly decided by one comparison. How deep a script gets is not changed. A `HostStackReserve` raised while a script runs
  counts for such calls from the next entry call.
- A compiled property read of a plain object that its cache answers costs less, and a regular-expression literal is compiled once
  for all the engines and realms that run one prepared source. What is billed against the limits has not changed.
- `EngineLimits.MaxNativeDepth`: where the script's own property read or write, operator or proxy operation (`Reflect.get` and
  `Reflect.set` included) makes the call past the bound, it now throws `RangeError: Maximum call stack size exceeded`, which the script can catch, and no longer ends the run with
  `JsLimitException`. A built-in or a host function calling back past the bound still ends the run as before. What is counted has
  not changed.

### Fixed

- The function constructors (`Function`, `GeneratorFunction`, `AsyncFunction`, `AsyncGeneratorFunction`) ask `IJsHost.GetCodeForEval`
  for each object argument before converting it, as ECMAScript requires; the `toString` of a code-like object is no longer called.
- The named properties object of a global interface shows a supported name even when the global object or an interface prototype below it
  has a property of that name, as browsers do. Only objects above it on the prototype chain hide the name.
- **Copied characters count against `MaxAllocatedBytes`.** A script could keep many copies of long strings (parts of a string used as
  `Map` keys, `concat`, case mapping, regular expression matches and other string built-ins) without the limit ever firing. Copies of 24
  characters or more are now charged, so allocation bills rise by what is copied. A host function reading a string held in parts is no
  longer charged for its copy, which is what a replay sees.
- `JsValue.GetHashCode` of a string that is not yet in one piece (built by concatenation) now agrees with `Equals`.
- A host's global object lists the built-in globals first, in creation order, as the default global does.

### Performance

- Functions and loops are compiled after 3,000 calls or loop turns, not 10,000, and get their calls without a frame after 9,000,
  not 30,000. Pages that make their functions anew run faster; .NET compiles more and uses somewhat more memory.
- A script getter or a Proxy `get` trap met by the interpreter runs as a frame of the running loop, like a called function, instead
  of through a nested .NET call. Such a chain no longer takes host stack, so `RangeError: Maximum call stack size exceeded` comes
  later: getters reach `MaxCallDepth` (10,000) and traps 600 levels also on a small thread, where 1 MB used to end trap recursion
  at about a hundred. Compiled code calls them as before. Hosts that set `MaxNativeDepth` get this too; the calls count toward it.
- Engines and realms that run one `PreparedSource` share its bytecode from the second evaluation on, instead of each compiling its own.
  Only what running never writes to is shared; `ReleaseReparsedBodies` lets go of it too.
- A function called back from a built-in or from .NET, and the clearing of a finished call, no longer go through the runtime's array
  helpers for a few values; `forEach`, `map`, `filter` and the like read a dense element once.
- Less garbage when a function is compiled again in a new realm: looking up code that is already translated allocates
  nothing, and the bytecode compiler reuses what it builds error texts in and makes fewer temporary lists.
- A function expression called where it stands holds nothing of the function around it in prepared sources and large scripts too,
  whatever the length of its body, so that function's environments are reused and less is allocated and billed.
- `slice`, `substring`, `substr` and `trim` share the characters of a long part with the string it is cut from instead of copying them,
  when the part is at least half of it, so a scanner that drops what it has read no longer copies the rest at every step.
- Listing the enumerable properties of a global object (`Object.keys(globalThis)`, `JsRealm.OwnKeys` with `onlyEnumerable`) no longer
  creates every built-in of its realm, about 180 KB a realm.
- Function objects and environments are 8 bytes smaller.
- `Array.prototype.filter` no longer leaves the smaller stores of its growing result behind as garbage.
- `String.prototype.match` on an unmodified RegExp no longer reads `flags` through its getters.

### Added

- **An application can choose the compile threshold,** with the `AppContext` value `RecursiveAI.OneEcma.CompileThreshold`
  (100 to 1,000,000 calls or loop turns; default 3,000).
- **An application can choose how early compiled code gets its calls without a frame,** with the `AppContext` value
  `RecursiveAI.OneEcma.FurtherFormsFactor` (1 to 100 times the compile threshold; default 3, as before).
- **A host that owns the job queue can see which function a job calls.** `HostJob.Callback` is the `then` of a job that follows a
  thenable or a promise, or the handler of a promise reaction, and null for an `await` resumption. The documentation now also says which
  realm a host call made while script runs uses: the current realm stays that of the running function.
- **A host can learn the realm a proxy was made in, also after it is revoked.** `JsRealm.RealmOfProxy` lets a host that calls a revoked
  proxy as a callback throw the TypeError of the proxy's own realm (from inside a host function through that realm's `Reflect.apply`).
- **A host can let a released realm's promise jobs run.** `ScriptEngine.ReleaseRealm(realm, ReleasedRealmJobs.RunPromiseJobs)`
  keeps the reactions, `await` continuations and thenable jobs that call the realm's functions, so that a page's `await` of a
  removed frame's promise continues. `HostJob.FunctionRealm` names the realm of the function a job calls, so a host that owns the
  job queue can refuse single jobs. Without the argument they are dropped, as before.
- **A host can ask how many ArrayBuffer bytes a realm holds.** After `JsRealm.TrackArrayBuffers`, `JsRealm.LiveArrayBufferBytes`
  counts the data blocks of the buffers made in that realm that the garbage collector has not taken.
- **A host that keeps wrappers itself can have the engine find them.** `JsRealm.SetWrapperResolver` is asked by `Wrap`,
  `TryGetWrapper` and `GetWrapper`, so that objects made with `remember: false`, which cost no weak table entry, keep their identity
  there. A wrapper of another object, engine, released realm or (unless the host allows it) realm is refused.
- `JsRealm.Wrap`, `TryGetWrapper` and `GetWrapper` throw when another thread is inside the engine, as other entry points do.
- `ScriptEngine.IsScriptRunning`: whether script is on the stack, read without capturing a stack or entering the engine.
- **A host has its say over `eval` of an object** (`IJsHost.GetCodeForEval`, ECMA-262 HostGetCodeForEval), so that a web page's
  `TrustedScript` is evaluated as its code.
- `CompileStringsRequest.Realm` names the realm of the `eval` or `Function` that was called, and `ModuleLoadRequest.TargetRealm` the realm
  a module is loaded into.
- **A host can give an object an immutable prototype** (`JsRealm.SetImmutablePrototype`), as Web IDL asks of the prototypes of a
  `[Global]` interface and of the global object itself.
- **A platform error is an error to `Error.isError`:** an instance of an interface with `JsInterfaceDefinition.HasErrorData`
  (`DOMException`) or of one derived from it.
- The named properties object of a `[Global]` interface has its class string (`[object WindowProperties]`), and a `[Replaceable]`
  setter takes a null or undefined `this` for the global object.
- **A host can sample the running script's stack,** for a sampling profiler. `ScriptEngine.RequestStackSample()`, from any thread,
  has `StackSampled` told the script functions that are running at the next safepoint; script goes on. `RequestStackSample(delay)` asks after a delay the engine times itself. Nothing is paid unless asked.
- **A host can make resizable buffers over bytes it manages.** `JsRealm.NewResizableArrayBuffer` and `SetArrayBufferData` give an
  `ArrayBuffer` whose `resize` the host carries out, and `NewSharedArrayBuffer(source, ...)` with `TryGrowSharedArrayBuffer` gives
  `SharedArrayBuffer`s of several lengths over one block: what the buffers of a `WebAssembly.Memory` need.
- **A host can surround the evaluation of an imported graph.** `JsRealm.ImportModule(specifier, aroundEvaluation)` imports into that realm and calls the host
  when the graph has loaded, with the step that links and evaluates it, so that a web page can treat it as a module script that is
  running (`document.write` ignored) and can tell an evaluation that awaits from one that is done.
- **A host can restrict what other realms reach through a window proxy.** `JsRealm.GuardWindowProxy` asks the host at each access which object the current realm gets: the window, or a stand-in that refuses what that realm may not see. Brand checks, warm inline caches and error explanations go through it too, so a host can follow `document.domain` between documents that share an engine.
- **A window proxy can have the child windows of HTML at its array indexes.** `JsRealm.SetWindowProxyIndexedProperties` takes a
  function of the index, which is also told when only the presence is asked; the properties are enumerable and configurable, and cannot be set, defined or deleted, as in browsers.
- **A host can hear of gets and sets made through a window proxy.** `JsRealm.ObserveWindowProxy` calls a host observer for property reads and writes that go through a window proxy, inside the call-depth guard and never re-entered; what the observer throws reaches script as an Error, except that running out of memory or stack ends the run at a limit.
- **A host can give back the memory of function bodies parsed again.** `PreparedSource.ReleaseReparsedBodies()` lets go, in every
  prepared source of the process, of the syntax trees kept so that the next engine need not parse a called function again. They go
  with the next full garbage collection; a later first call parses the body again. Nothing script can observe changes.
- **A host can define many operations or deferred properties at once.** `JsInterface.Operations(names, lengths, factory)` and
  `JsRealm.DefineDeferredData(target, names, attributes, create)` do to script what the single forms do; what a realm never uses costs
  it no object of its own, and one list and factory can serve every realm.
- **A host with its own event loop is told when there is work to pump.** `ScriptEngine.HostWorkReady` is raised when work from
  outside is queued into an empty queue, on subscribing while work is left, and when an outermost call into the engine ends with
  queued host work or engine jobs left. Before, an idle loop could not learn that an async host method had finished.
- **A host can make an `ArrayBuffer` over the first part of a .NET array.** `JsRealm.NewArrayBuffer(bytes, length, charge)` shows script the first `length` bytes and nothing of the rest, so a host that keeps spare room at the end of an array can grow a buffer without copying: detach it and make a longer one over the same array.
- **A host can end only the work that is running.** `ScriptEngine.InterruptKeepingJobs` stops it like `Interrupt` and leaves the queued
  jobs, promise reactions and `await` continuations alike, and the rejections noted so far. `Interrupt` and `Terminate` still drop them.
  Record log event 51 (additive).
- `JsLimitException.JobContext` names the work a limit ended, for hosts that set `CaptureJobContext`. The documentation now warns that
  a timer or thread made in a task-returning host method reads that method's context from `ScriptEngine.JobContext` for as long as it
  lives.
- **A global or other data property can be made when it is first needed.** `JsRealm.DefineDeferredData(target, name, attributes, create)` defines a property that is there from the start for `in`, key listings and attribute changes, and whose value `create` makes at the first read. A host with hundreds of interfaces per realm builds only those a page uses.
- **Attributes cost little until they are used.** `JsInterface.Attribute` makes its getter and setter functions when something first needs them, and the new `JsInterface.Attributes(names, factory, flags)` asks the host for their delegates only then. For an interface of 1,916 attributes of which a realm uses few, what the engine holds falls from about 2 MB to 0.3 MB with `Attribute` and under 0.2 MB with `Attributes`. Nothing script can observe changes.
- `JsInterface.LegacyFactoryFunction(..., exposeOnGlobal: false)` leaves the global property to the host.

### Changed

- **`hasOwnProperty` and computed writes that add a property do less work** on ordinary objects: no property descriptor is built to
  answer the first, and the second often skips looking the key up on the prototype.
- Faster reads of names an object does not have, at sites that have met many kinds of object: they no longer stay on the general
  path for good after a prototype changes shape, as a built-in prototype does early in a page's load.
- **Less memory allocated by functions called where they stand.** A function expression that is called at once and names
  nothing of the function around it keeps none of its variables alive, and in strict code is one object for all its calls;
  compiled code also reuses the variables of a block it has left, as the interpreter does. Less is counted against
  `EngineLimits.MaxAllocatedBytes`.
- **Reading platform objects costs less when no log records the run:** attributes, and indexed and named properties.
- Less allocation: a named function expression that never says its own name gets no environment to bind it, and `Object.keys` and
  `Object.getOwnPropertyNames` of plain objects of one shape read one list until it is written. Fewer bytes are charged against
  `MaxAllocatedBytes` for the former.
- Array literals of constants (`[2, 4, 45]`) allocate no element store until written, in the default mode.
- **A prepared source keeps a function body from the second time it is parsed again,** not the first, so what one engine alone calls
  costs no lasting memory. Such a body is parsed once more than before. Nothing script can observe changes.
- **Less memory per compiled function:** the pool of finished call frames starts with room for one.
- **Array methods read a platform object's elements straight from its indexed getter** (`indexOf`, `forEach`, `for...of` and the
  others over a `NodeList`), where nothing is recorded; `indexOf`, `lastIndexOf`, `forEach`, `map`, `filter`, `some`, `every` and
  `reduce` then ask the getter once for each element and not twice.
- `JSON.parse` with a reviver copies a long `context.source` only when script uses its characters, so a reviver that does not read
  it no longer makes a second copy of every long string in the text. The copies that are made now count against
  `MaxAllocatedBytes`.
- Reads of platform object members and of names they do not have are faster when a program reads more names than a few, or by computed keys, and no longer allocate once warm; so are members such as `item` and `length` of collections with named properties.
- **Fewer property lookups.** An assignment that adds a property the prototype chain has as writable data no longer takes the
  general path, and its site remembers it; computed reads and writes make their key once, also when it is still a rope.
- Reading an indexed or named property of a legacy platform object costs less when nothing is being recorded.
- `Number.prototype.toString` with a radix other than 10 allocates only its result, where it made a string builder for each call
  and a `BigInteger` with one operation per digit.
- **Reads of an object's own getter, and reads at sites that see many object layouts, are faster.** Exports defined with
  `Object.defineProperty` and missing or inherited properties of many differently built objects are answered from the site's cache.
- Less allocation: assigning a property to a function no longer makes its `prototype` object, and `Array.prototype.concat` and the other methods that create an array through ArraySpeciesCreate allocate less when `Array` is unchanged.
- **Faster calls of compiled functions that iterate, spread, take rest parameters or use regular expression or template literals,
  `instanceof` or `typeof` of a global:** they now run without a heap frame.
- A computed read on a string (`text["charCodeAt"]`, `text["length"]` with the name in a variable) costs less: the realm is
  no longer looked up again for it, and the rarer kinds of element read are no longer on its path.
- **Interpreted code runs faster.** The interpreter's dispatch loop is kept apart from its exception handling, so its position and code stay in registers: about 4% fewer cycles on framework update code, 9% on call-heavy code. As a result, native callbacks that call back into interpreted script (`map`, `call`, getters) nest about a quarter less deep on small threads before the usual catchable `RangeError`.
- **Reading a name that a platform object doesn't have is faster.** A host object remembers that a name is on no object of its prototype chain until any object of that chain changes. Named-property objects, window proxies and proxies are never cached.
- `JSON.stringify`, wrapping a .NET object, `JsRealm.RealmOf` and `CaptureStack` allocate less.
- Faster: `Object.assign` from an object that keeps its keys in a dictionary and `concat` of dense arrays.
- **Scripts that are loaded again run compiled sooner.** A function takes up code already compiled for the same bytecode after 16
  calls or loop turns instead of 10,000.
- **Large objects take less memory.** An object with many properties, such as a global object or a prototype with hundreds of host members, now keeps its keys and their index in about a third of the room in every realm. Behaviour, billed memory and recordings are unchanged.
- **A host's interfaces cost less memory per realm.** The members of interface prototypes, and the constants of interface objects, take
  about an eighth of the property storage until a realm uses them, and a regular operation that is never called about a third less
  memory. A realm with a few hundred interface members is some tens of kilobytes smaller. Nothing script can observe changes.
- **Faster structured cloning of strings.** Strings are copied into and out of the serialized bytes whole instead of one character at
  a time. The bytes are unchanged.
- **Faster `value[name]` on strings and other primitives:** a property or method read by a computed name costs about what `value.name`
  costs.
- **Less garbage from strings being built.** Reading a method, a missing property or past the end of a string made by appending,
  and comparing it with a string of another length, no longer copies it. Limits are reached where they were. Reading past the end
  of any string is also faster.
- **Script that runs for the first time takes fewer steps in the interpreter.** Frequent sequences of instructions run as one step. The
  first run of five web-framework benchmarks needs about 13% fewer processor instructions together. Results, limits and error positions
  are as before; while script is still running, the object of a finished method call can stay alive a little longer.
- **Very large functions are compiled too.** A function too large for one .NET method used to stay interpreted however often it ran. It
  is now compiled in several methods. `JsValue` is no longer declared `readonly struct`; its members are `readonly` one by one, and it is
  as immutable as before.
- **More of a compiled function runs without calls into the engine:** a `switch` over strings is one jump, comparisons and `typeof` are done in
  place, `for`...`in` over a plain object walks its keys directly, a function that only reads `arguments` makes no object for it, and
  common built-ins such as `charCodeAt` are called directly.
- **Calls between compiled functions no longer make a frame object.** A compiled function that needs nothing of a frame (no `arguments` object that is passed on, iterators, spread or `super`; `try` is fine) is called with its arguments as they are, from compiled code and from built-ins that call back. A function is compiled in its plain form first and gets the forms that make calls cheap only when it has gone on being called three times as often again, so the first run of a script compiles about what it did before. Results, errors and their stacks, steps, limits, billed memory and recordings are unchanged. Recursion that goes through a built-in on every call (a `map` or `forEach` callback that recurses) stops up to about a quarter earlier than before on small threads on Windows, with the same `RangeError` a script can catch; recursion that goes through a built-in or a getter only now and then gets deeper, and plain script recursion is unchanged. That depth always followed from the thread, not from the script. While a script runs, the function and receiver of a finished call can stay referenced until the step counter is next refilled (at most 4,096 steps).

### Fixed

- A replay of a damaged or altered record log could be given more fuel or memory than its limits allow. Counts out of range are
  now refused as a damaged log, and a count in the log never gives back what the replay has used.
- **A replay of a run that `Interrupt` or `Terminate` stopped could go another way** ("the replay asked for EntryEnd but the log has
  Stop"), as in 1.6.0 and 1.7.0: after a host call that the log does not hold, such as making text of a string built from pieces or an
  event loop waiting for host work, and after a .NET exception from a host function, whose `Error` the replay did not bill. The latter
  also moved the place where a replay met a memory limit. Recordings made now replay; the billing fix also holds for older ones.
- The error of a JSON module that does not parse is placed in that module (file, line and column) instead of in its importer, and `JsRealm.TryGetErrorPosition` gives that place, also for a module that does not parse.
- Structured serialization with a transfer list looks for a detached `ArrayBuffer` after the value has been serialized, as HTML orders it: an exception from a getter comes first, and a buffer that a getter transferred is a `DataCloneError`.
- Structured cloning copies `Object.prototype` as a plain object instead of refusing it, as HTML has it.
- **The error a module graph reports is the first in the order of the graph**, not that of the module whose load happened to finish first. A module the host fails is reported before one that does not parse, as HTML has it. After the host fails a load, only the modules that could come before it are still asked for, and the failure is reported once those asked for have answered.
- Every import of a module whose source did not parse throws the same error object, as ECMA-262 says, instead of parsing again.
- Errors from loading, parsing or linking a module are of the realm that asked for it, also when the host answers later.
- **A platform object reads an array's `length` through its prototype chain.** With an array between the object and the interface
  prototype that also has a `length`, the read skipped the array and took the interface's.
- `RunHostCompletions`, `RunUntilIdle` and `Await` called with a token that is already cancelled take nothing off the queue, and
  throw `OperationCanceledException` where work is left there. Before, they took a finished host task and dropped its result, so its
  promise never settled.
- The `return` function of the async iterator made from an `IAsyncEnumerable<T>` has `length` 1, as Web IDL gives it (was 0).
- **An interface declared after script has run took what script had put on the built-ins.** `ValueIterable`, `Maplike` and
  `Setlike` read `Array.prototype`, `Map.prototype` and `Set.prototype`, and `JsRealm.WellKnownSymbol` read the global `Symbol`:
  a getter there ran in the middle of the host's set-up, and a throwing one broke the interface. They use the realm's original
  functions and symbols.
- **Compiled code no longer keeps its syntax tree.** A function that had not been called yet kept the tree of its whole script, so compiled functions held theirs for as long as it did. Now only functions still to be compiled keep a tree, their own.
- **Scripts hold less memory for functions that are never called.** When the entry that read a script or module ends, the bodies of the functions still not called are dropped and parsed again at a first call (about half the memory of a 280 KB library).
- **A `return` out of a loop inside a `for await`...`of` loop closed the wrong iterator**, without an error, in every version up to and
  including 1.7.0: from a `for`...`in` loop the outer iterator stayed open, and from a `for`...`of` loop the inner iterator's `return()`
  was called twice and the outer one's not at all. This was a known issue of 1.7.0; it is gone.
- **A `break` or `continue` in a `finally` block that a `return` ran through** left the iterators and `for`...`in` state of the inner loops
  behind, in every version up to and including 1.7.0: an outer iterator could stay open without an error, or a later step failed with a
  `TypeError` or an internal error.
- **A recorded run replays when a host function threw an error of the engine** (one it made with `NewError`, `NewException` or `NewErrorObject`, or an
  error script passed to it). The replay ran the function again, and one that kept state could then do something else, so that the replay
  diverged. In all versions from 1.0.0 to 1.7.0. Errors of another engine and other thrown objects still run the function again; see
  "Replay" in `docs/host-api.md`.
- **A replay ends where the wall clock or a cancellation ended a waiting event loop.** When `RunUntilIdle`, `Await` or their async forms
  were stopped by either while they only waited for host work, the recording said nothing: the replay went on without the limit and did
  not report a difference. Record log event 52 (additive); recordings made before still replay as they did. In all versions from 1.0.0 to
  1.7.0.
- **`RunUntilIdleAsync`, `AwaitAsync` and `EvaluateAsync` notice a stop while they wait for host work.** `Interrupt`, `Terminate` and the
  wall-clock limit did nothing until the host posted something, so a wait for work that never came did not end; the blocking loops and
  cancellation were not affected. In all versions from 1.0.0 to 1.7.0.
- **A released realm no longer stays in memory because one of its `WeakMap`s has a long-lived key.** `m.set(window, {})` in a frame kept the whole frame for as long as the window lived. `ReleaseRealm` now moves the entries of the realm's weak maps from the keys into the maps; they answer as before. A map of a live realm is unchanged.
- **A replay of a run that the wall clock ended under `RunWithBudget` could diverge,** where a host function ran the script under
  its own budget: the replay ended by its own clock before it got there. 1.6.0 and 1.7.0 have the fault.
- **A replay no longer diverges where a host function started one task that was already complete** and then threw: a .NET exception, a value or an error object.

## [1.7.0] - 2026-12-26

In short:

- Recursion through .NET code goes as deep as the thread's stack allows and ends in a `RangeError` script can catch, no longer in an
  uncatchable limit after 120 levels.
- `super[key] ||= value` (and `&&=`, `??=`) could give a wrong value without an error in every earlier version. It is fixed.
- One TypeScript check is now limited in what it makes.
- A `return` out of a `for`...`of` loop could leave the loop's iterator open, without an error, in every earlier version (after some
  classes, `for`...`in` loops or `o[k] ||=` in the loop). It is fixed.
- Much less garbage, above all from promises, `await` and generators. The speed figures below are for single operations: we do not
  promise that pages or whole programs run faster.
- **Known issue:** a script that links your wrapped .NET objects into a long chain can still stall the whole process in garbage
  collection, unless you turn on one of two new switches: `HoldsWrappers` or `EngineLimits.BoundWrapperChains` (see Added).
- **Known issue,** in 1.6.0 too: the replay of a run can diverge where a host function throws an object that the record log cannot
  hold: an error object, one of this engine's (`throw new JsException(realm.NewError(...))`) or of another engine's, or an object
  that contains functions. The replay then runs the host function again, and if the function keeps state, so that it does something
  else the second time, the replay goes another way. The run itself is not affected; `ScriptEngine.Replay` says so in
  `ReplayResult.Divergence`. To avoid it, throw a .NET exception of your own that is not a `JsException`.
- **Known issue,** in 1.6.0 too: the replay of a run that another thread stopped with `Interrupt` can diverge, depending on the moment of
  the stop. The run itself is not affected; `ScriptEngine.Replay` says so in `ReplayResult.Divergence`.
- **Known issue,** in 1.6.0 too: a `return` from inside a `for...in` or `for...of` loop that is itself inside a `for await...of` loop can
  close the wrong iterator. From a `for...in` loop, the outer iterator is not closed; from a `for...of` loop, the inner iterator's
  `return()` is called twice and the outer one's not at all. No error is raised. To avoid it, leave the loops with `break` and return
  after them.

### Changed

- **Deep recursion through .NET code is a `RangeError` script can catch.** Recursion through `map`, `forEach`, `call`, getters,
  constructors, proxies, host functions that call back into script and `[JsExport]` bindings used to end the run with a
  `JsLimitException` after 120 levels, whatever the stack. It now goes as deep as the thread allows, up to `MaxCallDepth`.
  `EngineLimits.MaxNativeDepth` therefore has no bound by default: a run that used to end in that limit now continues. A host that
  wants the limit sets it, and gets it as before. A recording that ended at the old limit replays to that end with
  `MaxNativeDepth = 120` in `ReplayOptions.Limits`, and reports a divergence without it. Through a host function that calls back
  into script, a 1 MB thread goes about as deep as in 1.6.0, where the stack already ended such a run (57 levels against 58), and
  an 8 MB thread about 870 levels where 1.6.0 stopped at 120.
- **Runs whose recursion the thread's stack ended can be replayed,** on a thread of any size (record log tag 44, additive). A replay
  that needs more stack than the calling thread has runs again on a larger one, so `ReplayOptions.Configure` can be called twice. A replay that does not meet the refusal where the
  run did says that it diverged. A run in which a structured clone ran out of stack cannot be replayed.
- **Recordings made by 1.6.0 or older can replay differently.** Where a fix below changed what the engine computes, the replay can
  give the corrected value without reporting a divergence: `Intl.Locale` information, `Intl` formatting of numeric strings beyond the
  `Number` range and a block-level function named `arguments` are examples. A recording that ended at the allocation limit can now
  replay past it, because the same script allocates less; the replay reports that as a divergence. A recording that converts a number
  of more than 10,000 digits cannot be replayed, and the replay says so: such numbers are now charged and polled differently, mostly
  with fewer steps, so some runs that ended at the step limit now finish.
- **A check of TypeScript source is limited in what it makes.** Types, long literal texts, members of wide objects, signatures and
  error messages add up to an estimated size; past it the check reports `TS2589` once and stops. The limit is
  `TypeUniverse.CheckSizeLimit` (1,000,000,000 by default) plus 1,500 for each character of source read, up to
  `TypeUniverse.CheckSizeCeiling` (2,000,000,000). Of the files of the packages we measured, each checked with what it imports,
  the heaviest used 71% of its limit. Very many or very long error messages are cut, and so is a literal text over 10,000
  characters inside a type. This replaces the warning under 1.6.0 that constructed source can take gigabytes without end: expect
  up to about 3 GB of process memory for one check of source written to use up its limit. It is not a memory bound: checking
  can still take minutes, and a universe used for many checks keeps memory across them, so keep a deadline for source you did
  not write.
  **What a check did not finish does not pass as checked.** A module that a stopped check did not get through is not `Success`
  and is never lowered, and `TypeScriptRunner` does not run anything of that check. A module whose check ended early for another
  reason (a limit, deep nesting, a fault of the checker) is no longer lowered when `EnforceAccess` or a `TypeScriptExtension` is
  in use, since both rest on the types; before, it ran without them for what was not checked.
- **Promises and `await` make much less garbage.** In the usual cases `await` allocates nothing. `then` on an unchanged promise and
  `next` of an async generator make no resolving functions. Measured on single operations: `for await` over an array allocates about a
  third of what it did, `Promise.all` and `allSettled` about a third to a half less, each `then` keeps 30 to 80 bytes less, and `then`
  and `Promise.all` are also faster. A host with its own job queue gains less, since it is shown the functions; `HostJob.Run` allocates
  less than half of what it did. These changes do not alter the order of jobs.
- **Generators and async functions make much less garbage.** The frames and scopes of completed calls are reused, as those of plain functions are. Bills for fuel and memory, limits and recordings are unchanged.
- **Loops with blocks allocate less.** The scope of a block that no closure holds is used again by the next one. What a script is billed for is unchanged.
- **A function makes its `arguments` object only when it needs one.** Reading `length` or an element and passing it to `apply` were already answered without it; now any other use makes it at that point, not on entry. A function that only sometimes passes `arguments` on no longer pays for it on the other calls. A sloppy-mode function that makes no object no longer allocates its parameter scope anew on each call. Results, limits and recordings are unchanged.
- **Destructuring an array literal makes much less garbage.** A swap such as `[a[i], a[j]] = [a[j], a[i]]` needs no array and no iterator object while array iteration is unchanged. Results, limits and replays are as before.
- **Functions with default parameter values allocate less.** Where nothing inside can capture them, their parameters and body variables no longer get two scope objects per call. Results, limits and replays are unchanged.
- **Derived class constructors are compiled**, and so are functions that use `super(...)`, `super.name` or private fields. They ran interpreted before, and each `new` of such a class from compiled code went back to the interpreter. Results, errors, limits and recordings are unchanged.
- **Compiled code is faster at three everyday operations:** the `length` of an array, `typeof x` compared with a type name, and `== null`. Results, limits and recordings are unchanged.
- **Functions with an object rest pattern (`const { a, ...rest } = o`) are compiled** when they are hot; before, they stayed interpreted.
- **A function whose parameters destructure or take a rest element has one environment**, as ECMA-262 says, unless a default value or computed key is among them; before it had two.
- **Calls into hot script from .NET and from built-ins are faster** (callbacks, getters, `call`, `apply`): a compiled function is entered directly.
- **Calling a bound function of a bound function takes one step, however long the chain**, and a bound function without bound arguments no longer copies the caller's. Results, and the steps a script is charged, are unchanged.
- **A property read or write at a place that sees a few object shapes costs about what it does where it sees one** (four shapes: about a quarter less than before).
- **Reading a global in compiled code costs about half** what it did, for properties of the global object.
- **Writing a global is as cheap as reading one**, several times faster than before, for `var` and `let` bindings and for properties of the global object.
- **Typed array elements are read and written faster**: about 1.7 times as fast in a loop of reads, 1.3 times in a loop of writes.
- **Small arrays filled out of order are many times faster.** An array that was written from the top down (`for (i = n - 1; i >= 0; --i) a[i] = ...`) kept its elements as string-keyed properties for good; with an index below 128 it now stays dense. The other side: an array with a single element at such an index takes up to 2 KB, and is billed that. Reading a hole or past the end of an array is faster too.
- **Reading what a host object has itself, or a name it does not have, allocates nothing.** A Window's global accessors, `window.name` through the window proxy and expandos on platform objects cost about 100 bytes a read before.
- **A Window's attributes are read several times faster**, as global names (`document`) and through `window`.
- **Interface members of objects with named properties** (`HTMLCollection`, forms, documents) are found through the member cache once the object has said it does not have the name.
- **A named getter of a legacy platform object is no longer called for a name the object or its prototype chain plainly has** (`collection.length`, `.item`), so such a read does not search the collection. A proxy or another object that answers for itself on the chain keeps the earlier order.
- **Releasing a realm no longer replaces every inline cache.** They are emptied where they are, so a release makes no garbage per property site.
- **Less is allocated and kept while loading a large script.** The parser uses the same objects again for each function body it only
  checks, a large function passed to a call (as module loaders are given) is read once, expression nodes are smaller, and compiling no
  longer copies large buffers or makes caches for code that never runs. On the scripts of two recorded page loads, parsing and compiling
  allocate about 45% and 55% less. Function bodies from 64 characters (before: 128) wait for their first call, and so do those in text
  given to the `Function` constructors, which also reads that text once instead of twice. A function of 64K characters or more passed to
  a call keeps its tree even if it is never called. Error reports are unchanged.
- **Syntax errors in minified code allocate far less.** Explaining one no longer copies the line it is on, which there is the whole file. Reports are unchanged.
- **Reading a character of a string that is being built no longer copies it.** A loop that appends and reads by index or `charCodeAt` allocates a small fraction of what it did. Limits are reached at the same point as before.
- **Spread, rest, `Object.assign`, `join` and new collections allocate less.**
- **Objects, arrays, functions, closures, environments, Maps and Sets take less memory.** Plain functions share their `length` and
  `name` values until one changes, the walk over an object a host returns reuses its collections, and compiled regular expressions share
  the sets for single characters.
- **A dropped prototype is collected, with what its methods close over.** The engine kept every class or function that had been the
  prototype of another function for the life of the realm, so a program that makes classes inside a function grew without bound, and a
  property site kept the prototypes of objects it had seen. Such programs also get fewer and shorter garbage collections. Results,
  limits and recordings are unchanged.
- **Syntax trees count against the record log's size limit.** The source of each distinct tree the log keeps counts (2 bytes per character, in a budget of its own of `MaxBytes`), so a long-running host that keeps building new trees no longer holds them all; past it the run can no longer be replayed.

### Fixed

- **`super[key] ||= value`, and the same with `&&=` or `??=`, could give a wrong value without an error** (all versions up to 1.6.0). When it did not assign, it left a value behind. Used inside a larger expression it could then change the result: with `super[k]` = 5, `1 + (super[k] ??= 7)` gives 5 instead of 6 in 1.6.0. It could also end the run with an `InvalidOperationException`, and as a statement of its own it failed inside a `for-of` or `for-in` loop. The notes of 1.6.0 name only the exception.
- **A `return` out of a `for`...`of` loop could leave the loop's iterator open**: `return()` was not called, without an error, in every version from 1.0.0 to 1.6.0. It happened when the loop's body had, before the `return`, a class with a private name (`#x`), a class with a `static {}` block, a `for`...`in` loop, or an `o[k] ||= v`, `&&=` or `??=` that did not assign. Some of these, repeated or followed by a second loop, ended in an error instead: several private names or two such assignments, in an internal error (1.0.0 to 1.3.0) or `TypeError: Cannot read properties of undefined (reading 'return')` (1.4.0 to 1.6.0); a `static {}` block with a second loop after its class, in an internal error (1.2.0, 1.3.0) or that `TypeError` (1.4.0 to 1.6.0); two `for`...`in` loops after one another, in an internal error (1.0.0 to 1.6.0). A recording made earlier of a run this changes replays with the corrected behaviour, or reports a divergence where that differs from what was recorded.
- **A released realm could still stall the process for a while.** After `ReleaseRealm` or `ReleaseWrappers`, a chain of wrapped objects
  that script had built kept every full collection slow (about 11 seconds each at 6,000 links) until .NET had finalized the realm's table
  of wrappers. Releasing now ends that at once, for every host that releases a realm, with or without `HoldsWrappers`.
- **An arrow function no longer keeps the call that created it in memory.** The call's arguments and temporary values are freed even while the arrow lives. Scripts that create many closures allocate less, and are billed less against `MaxAllocatedBytes`.
- A tagged template's array no longer stays in memory after the code that made it is gone.
- **A long-lived `TypeUniverse` lets go of types nobody refers to.** A server that checked new versions of its modules in one universe kept every old version in memory. Types made of checked code are now held weakly: once nothing refers to an old version, its types and checked program are collected. No call is needed, and the table of type comparisons shrinks with them. While anything holds a type, it stays the one type for that shape.
- **A replay no longer keeps every object that crossed between script and .NET alive.** It held all of them, so a long run took far more memory to replay than to record, and a host that counts or gives back memory as objects are collected could refuse in the replay what it allowed in the run, without a divergence. A replay now holds an object only until the last event of the log that names it, except that up to the last collection point at which a weak target died it still holds them all, so that a `FinalizationRegistry` only the host keeps cleans up as it did. The log format is unchanged. When .NET collects an object still differs between runs.
- **The wall clock holds for host functions that call into script.** A host function calling a short or empty function in a loop was never stopped by the wall clock, cancellation or `Interrupt`, in 1.6.0 too. Calls into the engine now look for them.
- **An interrupt no longer loses queued host work, with or without a stop token.** When the event loop found a stop request, a cancellation or a limit as it was about to run the next dispatched action or host-task continuation, that one was dropped, and a lost continuation left `RunUntilIdle` waiting for ever. It now stays queued.
- **A replay no longer diverges where a host function started a task that was already complete** and then met a limit under `RunWithBudget` or threw an error object it made.
- **Recorded runs ended under a host function replay.** A wall clock or cancellation met by the calls or charges of a host function now leaves an event (record log event 49, additive), so the replay ends at the same place, also in a call without an end (docs/record-log.md lists what a replay still does not follow). A stop the event loop found between entry calls replays too.
- **Replays under a host job queue keep the functions `Configure` defined.** They were replaced by stand-ins, so a run that needed one to run again diverged.
- **A replay of a run that reached a limit inside a host call ends at that limit.** Where the engine reached the limit while working
  for a host function (most often making the promise of a task), `ScriptEngine.Replay` threw `InvalidOperationException`
  ("Internal engine error: ReplayDivergedException") instead. The recorded run itself and its report were right.
- `ScriptEngine.Replay` threw an `InvalidOperationException` for some replays that went a different way from their recording; it
  reports them in `ReplayResult.Divergence`.
- A rejection over a platform object is explained as fully as a replay of its log explains it.
- **A host hook that throws while an `await` is being set up** no longer leaves a job behind that resumes the function later. Jobs run from `IJsHost.JobEnqueued` while the job is an `await`'s now wait for the next drain, after the function has suspended.
- **A generator survives a `next()` that is refused.** Where `next()`, `throw()` or `return()` of a generator or async generator
  got a `RangeError` for the stack or the call depth before its body ran, the generator was completed. It now stays where it was.
  Recordings made by earlier versions replay as they ran (record log event 47).
- **`yield*` after a caught `throw()` or a caught rejected `await` no longer fails** with "The iterator does not provide a 'throw' method", and after a `return()` that a `finally` block takes, it runs instead of ending at once. Recordings made by earlier versions replay as they ran (record log event 47).
- **`await` of a promise whose `constructor` getter throws now throws at once**, as ECMA-262 says; the exception arrived one job late. Recordings made by earlier versions replay as they ran (record log event 47, additive).
- **An async `yield*` that the inner iterator's `return()` completes takes one microtask less**, as ECMA-262 14.4.14 and Node do. Recordings made earlier replay in the earlier order (record log event 50, additive).
- **Corrected where the test262 `staging` tests and Node showed a difference from ECMA-262:** `(eval)(x)` is a direct eval; a shorthand initializer in a subscripted literal (`[{a = 0}.x] = []`) and a call with a default in a destructuring pattern are SyntaxErrors; `delete a?.b` is `true` when the chain stops early; a computed class field names its anonymous function or class; an anonymous class under a computed field or object literal key has its name before its static elements run; `new Function` no longer binds `anonymous` inside the function; class heritage and computed keys are strict code inside a sloppy function, writes to `super` and spread `eval` there included; `super(...)` takes the parent constructor before its arguments run; the legacy `caller` property looks past `eval` code; and the legacy static properties of `RegExp` start as the empty string instead of throwing.
- **"Super constructor … is not a constructor" names the class and the constructor as Node does**, instead of always saying "anonymous class".
- **A default value in a `catch` pattern that reads a later name of the pattern** (`catch ({ p = q, q = 1 })`) now throws a `ReferenceError`, as the specification requires, instead of giving `undefined`.
- `export async` without `function` on the same line is a syntax error, and an unexpected `async` is worded as Node words it.
- **A function whose `prototype` could not be made for lack of memory is no longer broken for good.** After a memory limit, every later use of that function's `prototype` on the same engine failed with an internal error (also in 1.5.0 and 1.6.0).
- **`replace` and `replaceAll` whose result would be longer than a string throw `RangeError: Invalid string length`** before building it; a large replacement template could end in an internal engine error.
- **An array iterator reads its index before the length**, so a `length` getter that advances it no longer changes which element is returned; one that exhausted the iterator ended the run with an internal error.
- **`Array.prototype.sort` neither reads nor writes the element** of an array-like whose length is 1.
- **A block-level `function arguments() {}` in sloppy code replaces the arguments object** once it is evaluated, as ECMA-262 B.3.2 says now.
- **A property site no longer answers for an object that only shares the shape of the ones it has seen.** An array whose prototype has a `length` could be read as having the prototype's (also `x.length = n` could call an inherited setter), and the same went for the indices of arrays and String objects, `NaN` and `Infinity` on typed arrays, mapped arguments and named properties of objects that override built-ins.
- **Assigning `stack` to an error the engine threw, or to one whose `stack` has not been read yet, is no longer undone by the first read.**
- **Writing `-0` as a string key of a typed array (`a["-0"] = 1`) no longer stores into element 0**; the key names no element (ECMA-262 10.4.5).
- **Script can no longer detach a buffer that has a detach key** (`JsRealm.SetDetachKey`): `transfer`, `transferToFixedLength` and a structured clone that lists it for transfer throw a `TypeError` and leave it attached.
- Named property lookups along platform objects joined by Proxies with traps no longer double with every object.
- **`import()` of a module that was already evaluated as an asynchronous dependency resolves**; before, its promise never settled.
- **Long numbers in text no longer take quadratic time.** `BigInt()` and comparing a string with a BigInt take linear time for hex,
  octal and binary and far less than before for decimal; BigInt literals in `eval` code, which no limit could stop (1 million hex digits
  took over a minute), are now fast and end at the wall clock, a cancellation or `Terminate`. `Number()` of a BigInt above 2^100064 and
  `parseInt` of a very long text in a radix other than 10 ended in an internal error instead of `Infinity`. `Intl.NumberFormat` reads
  long hex, octal and binary strings under the step limit.
- **Formatting a `BigInt` of hundreds of thousands of digits through `Intl`** (`NumberFormat`, `toLocaleString`, `PluralRules`) took
  half a minute that `Terminate` could not end. It now takes a few seconds for a million bits, the text is charged by its length, and
  every limit ends it.
- `0x`, `0o` and `0b` text converted to a number is rounded once and gives `Infinity` past the range.
- **`Intl.Locale` information follows ECMA-402**: `getCalendars` lists every calendar CLDR prefers for the region; the `sd` and `rg` keywords select the region; `getHourCycles` comes from the region's time data; `getTextInfo().direction` is `undefined` for a script whose direction is unknown.
- **`Intl.NumberFormat` formats a numeric string that rounds to an infinite `Number` as infinity** and one that rounds to zero as zero, as ECMA-402 says; an exponent beyond a million was a `RangeError`.
- **A wall-clock time in a named time zone whose instant is out of range is a `RangeError`**; before, such a value could be made.
- **`Temporal.PlainMonthDay.from` accepts any integer year** with the ISO calendar, where the year only decides whether February has 29 days.
- **`withCalendar` and other calendar arguments accept an instant string** such as `2000-10-11T11:30Z[u-ca=buddhist]`.
- TypeScript checker: a `catch` block keeps what was known about everything its `try` block does not assign.
- TypeScript checker: destructuring a union of tuples gives each name the type at its own position, not anything in any member.
- TypeScript checker: spreading a value with an index signature keeps the signature (`{ ...record }` is no longer `{}`).
- TypeScript checker: a type parameter is inferred through a mapped type that wraps each property (`{ [K in keyof T]: Box<T[K]> }`).
- TypeScript checker: `as`, `===` and `switch` accept a value of an unbounded type parameter, or `d[k]` with a generic key, against any concrete type.
- TypeScript checker: the type expected of a generic call reaches a generic call written as its argument when that type is a function (`sort(people, then(by("age")))`).
- TypeScript checker: no false TS7022 when a function with a written return type calls, from a callback inside it, the variable being initialized.
- **A constraint that leads back to itself no longer overruns a deadline.** A method constrained by its own interface ran thousands of frames deep before it was given up with `OETS0003`, and leaving them took seconds; it is now refused with `OETS0004` in milliseconds.
- **A very long dotted type name is read in time that grows with its length.** 200 KB of `typeof a.b.c…` took many seconds.
- **Constraints that name their own type parameter are checked.** `N<number>` for `interface N<T extends N<T>>` passed, as did `T extends T` and `T extends L<T>['a']` where `a` is a `T` (now `TS2313`). Against such a constraint whose members are all optional, an argument that shares none of them is now `TS2559`. The global `Object` is accepted there, as `tsc` accepts it.
- **A few lines of recursive types with a large type argument no longer take minutes to check.** Each instance's name was written out whole before it was cut; five lines took 146 s and now take a few.
- **`import("...")` types are checked.** `import("./b").Name`, with type arguments, and `typeof import("./b")` were refused with `OETS0006`.
- **A generic interface, class or alias may name itself in its constraints and defaults.** `interface N<T extends N<T> = any>` failed with `TS2315` "Type 'N' is not generic", or left an interface that extends it without its members.
  A default such as `type D<T, V = D<T | 'x', number>> = ...`, which `tsc` accepts, failed with `TS2589`.
- **One REPL cell can no longer make every later cell fail.** A cell that declares a type too deep to work out, such as a chain of a thousand generic aliases, was accepted, and each later cell of the `ReplEnvironment` then failed with `TS2589` or `OETS0003`. Later cells now check; one that uses the type is refused where it does.

### Added

- **.NET objects can hold their own wrappers**, which closes the garbage collection stall through host objects for those that do. A script could link wrapped
  objects into a long chain through references between the .NET objects, and the .NET collector then stopped every thread for seconds
  (6,000 links) or much longer, whatever the engine limits. This is opt-in: set `[JsExport(HoldsWrappers = true)]` on a `partial` class,
  or implement `IJsWrapperHolder`. Do not use it on objects that get copied (a record's `with`, `MemberwiseClone`): a copy keeps the
  original's wrappers and their engine in memory until it is wrapped or collected. It is off by default: objects without it
  behave as before, and unless `EngineLimits.BoundWrapperChains` (below) is on, chains through them still stall the collector.
- `EngineLimits.BoundWrapperChains`, **off by default**, for hosts that run scripts they do not trust. A script can link your .NET
  objects into a chain, through what it puts on their wrappers, so that every full collection stops all threads for seconds or
  minutes. With the setting on such collections are much shorter, but long chains are not free (at 50,000 links, 0.1 to 37 s on
  heavily loaded machines), and dropped objects whose wrappers lead to each other can stay until the realm is released. **Unless
  you turn it on (or your classes hold their own wrappers), the stall is still there.** See "Chains of wrappers and the collector"
  in `docs/host-api.md`.
- **A fault inside the engine has its own type, `JsInternalException`**, derived from the `InvalidOperationException` it was before. `InnerException` is now the original exception, script cannot catch it (two paths can still give script a catchable error for a fault: an engine operation that a host function calls on a `JsRealm` or object directly, and the replay of a run whose synthetic module factory failed), and `ScriptEngine.HasFaulted` says the engine should be discarded. What host code throws reaches the application with the same type as before. *What a call can throw* in docs/host-api.md lists everything a host has to handle.
- **A host function that works for long can tell when to stop.** `ScriptEngine.StopToken` is cancelled by `Terminate`, `Interrupt`, the wall-clock limit of the run or budget, and the evaluation's cancellation token. Once it has fired, the run ends with that limit when the function returns, whatever it returned or threw. Reading it is not recorded. A run ended this way replays, except where the function had opened a budget of its own or a call into the engine was cut short; such a recording is marked as not replayable (record log event 48, additive).
- **A host can charge its own work and memory to a script's budget.** `ScriptEngine.ChargeSteps`, `ChargeMemory` and `ReleaseMemory` count against the current budget's limits, and `JsRealm.NewArrayBuffer(bytes, charge: false)` adopts an array the host has already charged. Recorded runs replay (record log event 45 and settlement outcome 10, additive). A resource limit reached inside a host method that returns a task ends the run, before or after an `await`; script can no longer catch it as a rejection.
- **A host that keeps wrappers itself can skip the realm's wrapper table.** `JsInterface.NewObject(target, newTarget, remember: false)` creates a platform object the realm does not remember, which costs less time and memory per object. The host then keeps one object per target and realm (see *Keeping wrappers yourself* in docs/host-api.md).
- **A host can forget modules.** `ScriptEngine.ForgetModules` and `JsRealm.ForgetModules` take module ids; the next import of each loads it again, what was taken from the old module keeps working, and once nothing refers to it the old module can be collected. Recorded runs replay (record log operation 24, additive).
- **A host decides about the collections weak references ask for.** `IJsHost.CollectForWeakReferences` (virtual on `DefaultHost`) is called where the engine asked the runtime for a background collection of the whole heap; the default does the same as before. A host that collects by itself can do nothing there and avoid that pause.
- **A replay says when tracing ran out of budget.** `ReplayResult.TraceBudgetExceeded` tells it from a divergence; replay with `ReplayOptions.Trace` off.
- In the repository, not in the packages: `tools/profile.sh` says why a script is slow, function by function.

## [1.6.0] - 2026-12-25

### Fixed

- **A .NET function that caught an exception and threw it again could let a script end the host process** with a stack overflow. When script
  and such functions called each other to some depth and the run then ended (a fuel or wall-clock limit, for example), .NET kept the
  whole dispatch of the exception on the stack below every `catch` that rethrew. We saw it in 1.5.0 with `catch { throw; }`, and with a
  catch that read the message first, on threads with 1 MB of stack (55 levels), 1.5 MB (80 to 118 levels) and 2 MB (95 and 105
  levels). Every call into the engine, and every .NET function called from script, now throws what passes through it anew, so the next
  handler up starts with a shallow stack. The exception object and its type are kept; its .NET stack
  trace keeps the throw and the outermost frames and loses the ones between. See "Exceptions that pass through your functions" in `docs/host-api.md`.
  Not covered: handlers that catch and rethrow in your own recursion, with no call into the engine between them, still add up.
- **Objects with a `JsLegacyPlatformHandler` could let a script end the host process** with a stack overflow, in 1.5.0 too, when a
  handler answered by reading another such object through the engine. The engine now makes sure the reserve for host code is free before
  every handler call, and script that asks for more gets a `RangeError`. The handler's flags (`SupportsNamed`, `HasNamedSetter` and the
  others) are read once, when the interface is defined.
- **The same could happen through `IJsHost.PromiseRejectionTracker`,** when a tracker read the reason and rejected another promise from
  what it found. A tracker called from inside a tracker now starts only where the reserve is free, and the rejection that asks for more
  gets a `RangeError`. A rejection is also listed as unhandled before the tracker hears of it, so one whose tracker throws is still
  reported.
- **A script could stall the whole host process through `WeakMap`** (seen in 1.5.0): the .NET collector needs quadratic time for a
  long chain of its entries and every thread stands still meanwhile, so a wall-clock limit did not stop it: 12,000 entries took
  about 20 seconds per full collection. A `WeakMap` value is now held by its key, and a collection over such a chain takes
  milliseconds, 200,000 entries included.
  A key keeps a record of about 48 bytes as long as it lives.
- **Errors thrown by host functions could stall the process in the same way**: where a host wraps the `JsException` of a callback in
  an exception of its own and script passes the error on to the next call, a few thousand links made every full collection take
  seconds. The error now holds what the engine keeps about it.
- **A script could still end the host process with a stack overflow** in 1.4.0 and 1.5.0, although the notes of 1.5.0 said such scripts
  now run or end in an error. A script chooses how deeply it recurses before it calls a .NET function, and the engine left that function
  as little as about 96 KiB of stack. There were two ways in: recursion through hot, compiled calls, and recursion through built-ins and
  operations that call back into script (`toString`, iterators, spread, `Symbol.hasInstance`, Proxy traps, `replace` and more).
  No setting in 1.4.0 or 1.5.0 rules it out, neither `CompileHotCode = false` nor a larger thread: update. Host functions that use little
  stack make it much less likely; none of our runs with functions using 100 KiB crashed.
- **Checking TypeScript could end the host process** (`RecursiveAI.OneEcma.TypeScript`, every version before this one). Update if you
  check source you did not write, and set a deadline for it: see the limits under Changed.
  - Short declarations of types that expand without end or contain themselves did it on a thread of any size, and a cancellation did not
    stop them. They now end in an error (such as `TS2589` or `TS2456`), and a cancellation or
    deadline stops the check.
  - Long chains of declarations that name each other (type aliases, interfaces, classes) did it from a few hundred on a thread with 1 MiB
    of stack and a few thousand on 8 MiB. They are now checked, or end in an error (`OETS0003`) where the thread has no room.
- **A check stopped by a limit could leave half-made types behind** for later checks on the same `TypeUniverse`.
  What it leaves half made is now dropped, and its modules are not kept for later checks. A cell that ran although its check was stopped
  declares its names as `any`.
- **Reading the types of a check that succeeded** could throw where no exception was documented. `JsonSchema` now throws its
  `NotSupportedException`, lowering a `LoweringException`, `ToString` of a type, signature or member prints `...`, and `TypeSymbol`
  documents what reading its parts can throw.
- **Two faults ended a run with an `InvalidOperationException` out of `Evaluate`,** which a host that catches only script errors does not expect. A result of
  `replace` or `replaceAll` that is too long for a string is now a `RangeError`, and a function first used just as a memory limit was reached works again
  afterwards on the same engine.
- Some declarations reported an internal error (`OETS0005`) where `TS2502` or `TS2589` belongs.
- A rare assignment to an inherited property made `Evaluate` throw an internal .NET exception, which script could not catch. It now sets
  the property.
- `Intl.NumberFormat` with scientific or engineering notation picks unit and currency names by the whole value: `1E4 bits`, not `1E4 bit`.

### Added

- **`EngineLimits.HostStackReserve`**, the stack that .NET code reached from script finds free. Unset, it is 64 KiB on a thread with
  256 KiB of stack, 192 KiB with 512 KiB, 400 KiB with 1 MiB, 512 KiB with 1.5 MiB and 1 MiB from 2 MiB up. **A .NET function that
  needs more stack than that can still overflow it and end the process**: set the property for such functions. See "Stack for host
  functions" in `docs/host-api.md`.

### Changed

- Deep recursion through built-ins ends in `RangeError: Maximum call stack size exceeded` sooner, because the reserve is kept free. On a
  thread with 1 MB of stack or less this can come before the `MaxNativeDepth` of 120. Such a run is not replayable, as before when the
  stack ran out. Deep recursion between hot functions moves to the interpreter sooner and runs as deep as before.
- **Calling an engine from deep in your own code** can now end in that RangeError where 1.5.0 ran the script: when the thread has less free
  than the reserve at that moment (about 1.2 MB on threads of 2 MB and more, 512 KB on 1.5 MB). Enter the engine from higher up, use a
  larger thread or set a smaller `HostStackReserve`. The figures above hold on threads where the host has entered an engine near the top
  of the stack; one entered only from deep code counts as a small thread.
- **The TypeScript checker reports some mistakes it used to miss:** a recursive type that names itself inside `&` or `keyof` keeps that
  part, which could silently become `never` before.
- **Limits in the TypeScript checker** for types that expand or contain themselves. **They do not bound memory:** as in 1.5.0, a few
  hundred bytes of constructed source can take minutes and gigabytes, and more source takes more. Set a short deadline for source you did
  not write. It ends the check, but does not bound its memory: in our tests a few hundred bytes reached 660 MB within 500 ms and 2.4 GB
  within 2 s. If that is too much, run the check in a process with a memory limit of its own.
  - One check may make 60,000 instances of type aliases, and 2,000,000 union, intersection and tuple entries while instantiating types;
    past either it reports `TS2589`. The packages we measured stay below 4,000 and 120,000.
  - A chain of 251 or more generic interfaces or classes, each extending the one before, is reported as
    `TS2589`, and so is one of generic type aliases that each use one declared later. `tsc` accepts such chains.
  - A property lookup over 100 nested steps (51 type parameters chained with `&`) is `TS2589`.
  - `JsonSchema` refuses types nested more than 200 deep with a `NotSupportedException`. The name shown for an alias instance is cut at
    500 characters.
- **Known fault,** in 1.5.0 too: a script can link .NET objects of your host into a long chain that stalls the whole process during
  garbage collection, where it can reach one of them other than through its own wrapper: through a second wrapper (`NewHostObject`
  again, a second realm, or `Wrap` after `ReleaseWrappers`), or through another wrapped object or host function that refers to it, such
  as a list object that holds its element. With 6,000 links a full collection took 7 to 33 seconds, with more links far longer, and no
  limit of the engine ends it. A host that exposes such references to scripts it does not trust has no complete protection in this
  version. A fix is planned.
- **Known fault:** returning a value from a generic function whose declared return type joins a recursive type and a mapped type with `&`
  can be reported as `TS2322` although it is correct.
- **Known fault,** in 1.5.0 too: after a generator has caught an error that came in through `throw()` or a rejected `await`, a later
  `yield*` in it fails with "The iterator does not provide a 'throw' method".
- **Known fault:** `super[key] ||= value`, and the same with `&&=` or `??=`, used inside a larger expression can end the run with an
  `InvalidOperationException` out of `Evaluate`, which script cannot catch.
- A `TypeUniverse` keeps memory from every check, as before, and a refused check can leave a few hundred MB each time. Use a new one for
  untrusted source.
- A thread that has run an engine keeps up to about 1.5 MB of its stack in memory.
- Callbacks from .NET into script cost about 40 ns more each on Linux, about 10% in our benchmark.
- `structuredClone` says so when it is the stack that ran out, instead of advising a higher `MaxDepth`.
- The engine now contains one piece of unsafe code, which reads the address of the stack and nothing through it.

## [1.5.0] - 2026-12-24

### Added

- **`ScriptEngine.ReleaseWrappers`.** A .NET object that was wrapped keeps its whole engine in memory for as long as the object lives. Call this when done with an engine that wrapped objects which outlive it.
- **A host can say that the time zone or default locale changed.** `ScriptEngine.ReloadHostDefaults` makes the engine ask `IJsHost.TimeZoneId` and `IJsHost.DefaultLocale` again at their next use, so `Date` (old objects too), `Temporal.Now` and new `Intl` objects follow the user's setting. It is logged, and a replay changes over at the same point (operation 22, additive).
- **The allocation limit counts more.** Entries added to a `DisposableStack` or `AsyncDisposableStack`, the stack `move` creates, `WeakMap` and `WeakSet` entries and new `FinalizationRegistry` objects are now charged against `MaxAllocatedBytes`.
- **Object guards.** `JsRealm.GuardObject(obj, guard)` asks the host before script changes the object: its properties, prototype and extensibility by every route, the entries of a `Map`, `Set`, `WeakMap` or `WeakSet`, the resources of a `DisposableStack` or `AsyncDisposableStack` (new kind `ReleaseEntries` for disposing and `move`), the registrations of a `FinalizationRegistry`, a `Date`'s time and a `RegExp`'s pattern. A change the guard refuses by throwing is not made, and script gets the error. Objects without a guard cost nothing, and a run with refusals replays exactly (record log tag 42, operation 23, additive). Buffer contents are not covered. See `docs/host-api.md`.
- **Where a value was thrown.** `JsException.ThrowSite` gives the file, line, column and span where an exception left script, for thrown
  primitives and for errors thrown again far from where they were created; `JsPromise.ThrowSite` does the same for a rejected promise.
  Reports put their main position there and label where the error was created. `err.stack` is unchanged. See `docs/stack-traces.md`.
- **`is not a function`, `is not a constructor` and `is not iterable` name what was written the way Node does** (`a?.b`, `super.zip` as
  `(intermediate value).zip`, `(a.b || z)`, `[1,2].foo`, `this[#p]`, computed keys), and the columns of those failures and of property
  reads after a call match Node's. Some `err.message` and `err.stack` text therefore differs from earlier versions.
- **`RecursiveAI.OneEcma.TypeScript`**, a new package that runs TypeScript, **with type checking as a preview**: the checker still reports errors in correct code. It gave a false error on 7 of 100 new everyday programs and accepts 70% of 2,798 source files from 13 npm packages; library code with heavy generics and JSX (not supported) is where it fails most. By default a type error is only a warning and the program still runs, and `tsc` remains the reference. The package parses TypeScript, reads its types, doc comments and access modifiers at run time, runs it by building syntax trees directly (no JavaScript text), turns types into JSON Schema and prints browser bundles. It runs namespaces and module blocks, `declare global`, `import x =`, `export =` and `using`, and reports TypeScript's grammar errors. Hosts extend it with `TypeScriptExtension`. See `docs/typescript-package.md`.
- **TypeScript checker and host API.** `ReplEnvironment.AddCheckedModules` is public: cells import what program checks already checked, and results that share a dependency give one copy of its types. It and `UseCheckedModules` refuse a result from another `TypeUniverse` with `ArgumentException`. By default the checker declares no host APIs (`TypeScriptExtension.HostApis` is `None`), so `console`, timers and `structuredClone` are reported as unknown unless the host says it provides them. Source that uses a feature an extension rejects no longer runs when the host's diagnostic code is TS9002 to TS9005. A typed array over any buffer prints as `Uint8Array`, without its type argument.
- **Run `.ts` files.** `TypeScriptRunner` runs TypeScript scripts, async bodies and module graphs (mixed with `.js`) in one call; type errors are reported and the program still runs unless the host requires checked code.
- **`TextRegionScanner`** (in the TypeScript package) says whether a position in TypeScript source is code, a comment, a string, template text or a regular expression, for source that arrives in pieces.
- The TypeScript parser ends quickly on unfinished and deeply ambiguous source (it could take exponential time on nested unclosed `(`, and far more memory than the text calls for on nested `<`) and no longer throws on a truncated `\u` escape; sessions that share a universe parse without waiting for each other; and the checker reports duplicate class members (TS2300, TS2392, TS2393, TS2804) and prints number literal types as JavaScript writes them.
- The TypeScript package takes source nested as deeply as the engine does (4096 levels, up from 300), also from a thread with a small stack. Checking nested loops and long reference chains, and lowering long element access chains, no longer take quadratic or exponential time; the browser-bundle printer keeps the `;` of an empty loop or `if` body; and a chain of more than 1000 classes is no longer reported as a cycle.

### Changed

- **Long chains built at run time.** Proxies, iterator helpers, built-ins handed to one another and the like now end in `RangeError: Maximum call stack size exceeded` past 600 levels, or earlier on a thread with a small stack (a proxy chain was limited to 512 before). Turning a nested array into a string ends this way past 300 levels; before, the depth depended on the thread's stack. Module graphs of any depth, calls and construction through bound functions of bound functions, and long async generator queues have no depth limit; bound function names no longer take memory quadratic in the length of the chain.
- **Loading scripts allocates and holds less.** Function bodies parsed again share the source's name cache, syntax lists are arrays of their exact length, the parser and compiler reuse their temporary records, and the record log keeps a long source by reference until the log is read. On four captured multi-script pages this is 14% to 21% fewer bytes allocated and 12% to 26% less held after the load.
- **Large bundles load faster.** Compiling a scope with thousands of declarations, as a bundle's wrapper function has, took time quadratic in their number; finding line starts and checking a logged source for lone surrogates use vectorised searches.
- **A weak-reference collection point no longer blocks on a full garbage collection.** Targets are reclaimed by the runtime's own or a background collection, and a replay reproduces the exact `deref()` that saw one gone (record log tag 41, additive).
- **Objects take less memory and time:** slots are sized from earlier objects of the same constructor, `delete` no longer builds a key index up front, reads of missing properties are cached, `Object.assign` into an empty object and `toFixed` allocate less.
- **Nesting.** Destructuring patterns (in declarations, assignments, parameters and `catch`) nest up to the same limit as other source, on any calling thread, and `ScriptEngine.StripTypes` covers chains of decorators, `declare`, `new` and `extends class`. Syntax trees built with `SyntaxFactory` may nest as deeply as the same program written as text, give or take a few levels at the limit.

### Fixed

- **A script could end the host process with a stack overflow**, which .NET cannot catch. Versions 1.0.0 to 1.4.0 are affected, with default limits. On a thread with a 1 MB stack, any one of these was enough:
  - a prototype cycle made of errors or typed arrays, on a stack of any size: `Object.setPrototypeOf(a, b); Object.setPrototypeOf(b, a); a.x`. The second call now throws `Cyclic __proto__ value`, as Node does;
  - a generator that starts itself again without end (`function* g() { g().next() }`), or about 120 generators nested through `yield*`;
  - a chain of about 800 iterator helpers (`it = it.map(f)`);
  - a prototype chain of a few thousand typed arrays or errors, `instanceof` with a function bound a few thousand times, or reading `stack` from an error whose `message` is an error, and so on some 2,000 deep;
  - a regular expression with about 200 nested groups, built when little of the stack was left;
  - 20,000 modules that each `export *` from the next;
  - in 1.4.0, a destructuring pattern nested about 1,500 levels deep.

  Hosts that raised `MaxNativeDepth` were exposed on larger stacks too. Such a script now runs, or ends in a `RangeError` or a limit report. If you run scripts you do not trust, update.
- **Named lookups through linked platform objects take time in proportion to the chain.** When objects with named properties had each other as prototypes, the time doubled with every object and no limit stopped it: 28 objects took over 10 s in 1.4.0. The walk now also counts against fuel, the wall clock and cancellation, and so does going round a prototype cycle made through a `Proxy`, which could run for ever.
- **Long chains count against the limits.** Walking a prototype, bound-function, proxy or scope chain costs a step for each link after the first 64, so the wall clock and cancellation reach it: on chains of a million objects and more, a 4 s limit ended the run only after a minute or longer in 1.4.0. Skipping values with an iterator's `drop` counts too, and the clock and cancellation are also looked at for each MiB allocated. `JsRealm.TryGetData` now returns `false` when it would have to pass more than 1,000 prototypes.
- **A loop of slow operations stops soon after its limit.** Many built-ins cost a step or so however long their input is, so a loop of them could run for minutes past the wall-clock limit, a cancellation or `Interrupt`: `Reflect.ownKeys` on an array of 300,000 elements went on for 55 s with a 2 s limit. Every call of a built-in now looks for a reason to stop, and operators that read a string of 4,096 characters or more (as a number or a property key) cost fuel by its length. One single call on a very large input can still take a second or two. Listing the keys of a string or typed array of a million elements or more counts against `MaxAllocatedBytes`. See `docs/runtime.md`.
- Converting a hexadecimal string of millions of digits to a number takes time in proportion to its length; it could run without end.
- Replaying a run that hit its fuel limit no longer ends the process when a platform object with named properties is in a local variable.
- **TypeScript: long conditions and large `switch` statements check in near-linear time**, without host stack that follows their length, and a cancelled check ends promptly.
- **A released realm is no longer held by what the engine keeps for reuse:** finished call frames, the place where the last value was thrown, and the members remembered for platform interfaces. In a browser host this kept a closed page of about 200 MB in memory. Code that still uses the realm's objects after the release can keep it until the next release; see `docs/host-api.md`.
- **A released realm no longer stays in memory while an object wrapped in it lives.** After `ReleaseRealm`, wrappers already held keep working, and `Wrap` through that realm returns a new object on each call.
- A `WeakMap` entry under a well-known symbol (`Symbol.iterator` and the like) no longer keeps the engine in memory for the rest of the process.
- Calling an anonymous class without `new` says `Class constructors cannot be invoked without 'new'`, as Node does.

## [1.4.0] - 2026-12-22

### Added

- **A compiled tier.** In fast mode, functions that run hot are translated to IL and compiled by the .NET runtime, so loops and calls run several times faster; the interpreter still runs cold code, every traced replay and everything under NativeAOT. Fuel, memory, depth limits, errors and the record log are the same in both tiers, and `ScriptEngineOptions.CompileHotCode = false` turns it off. See `docs/executor.md`.
- **Host context that follows asynchronous work.** `ScriptEngineOptions.CaptureJobContext` and `ScriptEngine.JobContext` let a host tell whose code set a promise reaction, async step, import, clean-up callback or host task in motion. A hook that throws ends the run with `LimitKind.JobContext`. Without a hook nothing changes. See `docs/host-api.md`.
- `CaptureStack(int.MaxValue)` returns every frame.
- **Platform members that return promises reject.** With `JsExtendedAttributes.ReturnsPromise`, an operation or attribute getter gives a rejected promise where it would have thrown (wrong `this`, argument errors, anything the host throws), as Web IDL requires. Static and namespace members have overloads that take the flag. See `docs/host-api.md`.
- **Release a realm.** `ScriptEngine.ReleaseRealm` drops everything the engine holds of a realm, for a removed or navigated frame: its objects that are still referenced keep working, its queued and later jobs never run (`HostJob.IsDiscarded`), and `JsRealm.IsReleased` tells. It is a logged host operation (record log operation 21, additive). See `docs/host-api.md`.
- **`document.all` for hosts.** `JsInterfaceDefinition.IsHtmlDda` gives the instances of a platform interface the `[[IsHTMLDDA]]` internal slot (ECMA-262 B.3.6: `typeof` is `"undefined"`, the object is falsy and `== null`), and `JsInterfaceDefinition.LegacyCaller` makes them callable. See `docs/host-api.md`.
- **`.ts` and `.mts` files on the command line.** `oneecma run` erases the types and runs the file as a module, with the `.ts` and `.js` files it imports, and does not type check; `oneecma check` erases the types and checks the syntax of that file. As a preview, `oneecma run --check` type checks the program first, reports type errors and still runs it (this also runs `enum`, namespaces and parameter properties), and `oneecma repl --ts` takes TypeScript.
- **Budgets per host entry.** `ScriptEngine.RunWithBudget` and `RunWithBudgetAsync` run one piece of work with the full fuel and wall-clock limits and, with `freshAllocation`, a new allocation count, then restore what applied before. Long-lived engines no longer die from the lifetime totals. Replay opens the same budgets and stops at the same places (record log tags 36 to 38 and `CallbackEnd` value 2, additive). Hosts that do not call them see no change. See `docs/runtime.md`.
- **Parse once, run in many engines.** `PreparedSource.Script` and `PreparedSource.Module` parse a source on any thread without an engine;
  `ScriptEngine.Evaluate(PreparedSource)`, `JsRealm.Evaluate`, `new HostModule(PreparedSource)` and `InMemoryModuleHost.Add` run it in any number of
  engines, at once or later, with the same behaviour, bills and record log as the text.
- **Programs built as syntax trees.** `SyntaxFactory` builds a `Program` from syntactic inputs only; `ScriptEngine.Evaluate(Program, SourceText)`, `EvaluateAsyncBody`, `Check`, `JsRealm.Evaluate` and `HostModule`/`InMemoryModuleHost.Add` with a tree run it with spans in the caller's original text. The engine analyzes the tree directly (scope analysis and every early error run over the tree itself; no JavaScript text is written or parsed) and refuses a malformed one with a report. See `docs/syntax-trees.md`.
- **Host data** on function, class and class-member nodes (`HostData`), read back with `JsRealm.TryGetHostData` and `JsRealm.TryGetClassMembers`.
- **Async script cells:** `ScriptEngine.EvaluateCell` (text or tree) runs a cell as an async function body whose declarations persist in the global environment.
- **`JsRealm.TryGetErrorPosition`** reports where an error value was created, in original-text coordinates.
- Record log tags 32 to 35 for tree and cell runs (additive).

### Changed

- **`JSON.parse` and `JSON.stringify` allocate less and run faster** on documents with repeated member names and layouts.
- **Object spread, `Object.assign`, `Object.keys`, `values` and `entries`** read ordinary objects without a lookup per key.
- **`for-in` loops, `for-of` over arrays, array destructuring and `arguments` objects allocate less.**
- **ReadyToRun hosts start sooner.** The engine avoids several framework generic types over its own structs and tuples, whose code the runtime compiled again in every process.
- **Large scripts load much faster and hold much less memory.** Function bodies are compiled at their first call; in sources of 512K characters or more, and in every source once an engine has parsed that much in all, the parse keeps no syntax tree for most of them and parses a body again when it is first needed. Every syntax and early error is still reported before anything runs.
- **Regular expressions are much faster.** Searches skip positions that cannot match, branches that cannot continue are not tried, and `test`, `search`, `match`, `split` and `replace` build no intermediate objects while nothing observable about the RegExp is overridden.
- **What regular-expression work costs in fuel changed:** input skipped by a search costs one unit per 16 code units and a branch ruled out by its first character costs nothing, so a run can reach the fuel limit at a different point than before. Replay is exact as before. Some patterns that used to stop at the backtrack-stack limit now run until the fuel limit.
- **Arrays whose final length is known are allocated once** (literals, rest parameters, `map`, spread, `concat`, `push` with several arguments), and `apply` reads dense arrays without building keys. Allocation-limit accounting for these changed with them.
- **String wrapper objects share one layout**, one-character strings are shared, and ASCII case mapping writes its result directly.
- **Weak-reference collection points are much cheaper.** A host-requested point no longer collects the whole heap twice and waits for finalizers: it usually collects the young generations only, and the whole heap once enough has been allocated to pay for it, so a target that has survived a few collections can take until such a point to die. `DefaultHost` now asks after an amount of allocation (32 MiB, or a quarter of the heap when that is more) instead of 8 MiB of growth; `WeakCollectionGrowthBytes` still sets it. No API changes; `$262.gc()` still collects everything.

### Fixed

- Minified code that nests several hundred levels deep, such as a long chain of conditionals, loads: it stopped with `Maximum nesting depth exceeded`. The default `ParseOptions.MaxDepth` is 4096 (was 512), for built syntax trees too.
- What a script may contain no longer depends on the stack left on the calling thread: parsing and compiling that need more continue on a thread with a large one, so a deep script loads from a 1 MB thread, and a replay of a run does the same.
- A `finally` block reached by `return` (or a generator's `return()`) from a block inside its `try` statement now runs in the scope it is written in (ECMA-262 14.15.3). It could read and write the bindings of the blocks jumped out of, and in fast mode stopped with an internal error when a function in the `finally` block used such a name.
- A traced replay of a failed module load gives the recorded report again; it added frame locals that the recorded one does not have.

## [1.3.0] - 2026-12-06

### Added

- **`JsRealm.TryGetData(target, name, out value)`** reads a data property, own or inherited, without running script and without allocating or logging; it declines accessors, proxies and platform objects with legacy handlers.

### Changed

- **Cheaper host operations.** `JsRealm.Get`, `Call`, `Construct` and the matching `ScriptEngine` members no longer allocate a closure, delegates or a copy of the arguments per operation, and build the "not ready" message only when it is thrown; `JsInterface.NewObject` keeps the interface chain per interface, starts every instance from one shared layout of its unforgeable properties and allocates no closure for `new.target`. Record log format and replay are unchanged.

- **Faster fresh engines.** `Boolean`, `BigInt` and the URI functions are created apart from `Number`, rarely read built-in objects (`Array.prototype[Symbol.unscopables]`, the iterator helper prototypes) and the text of a failed call's callee are made only when needed, and parse and compile allocate less.

### Fixed

- Under heavy multi-threaded use on .NET 10.0.15, the runtime's compiler could crash the process while tiering up the array sort routine; that routine is now compiled fully optimized from its first call.
- The README and the Intl guide now describe 1.2 (Temporal, every CLDR 48 locale and calendar, the current test262 result), and the benchmark notes state which rows are at parity within the measurement error.

## [1.2.0] - 2026-12-05

### Added

- **Fast mode, the new default.** `ScriptEngineOptions.Mode` selects `ExecutionMode.Fast` (an untraced tier with frame-slot locals and fused loop steps) or `ExecutionMode.Friendly`. Values, exceptions, limits, `err.message`, `err.stack`, the record log and the reports are identical in both: an uncaught error in fast mode is explained by replaying the recorded run in friendly mode. Measured rows against another .NET engine are in `docs/benchmarks.md`.
- **Faster startup.** Built-ins are created by area the first time a script reaches them, built-in objects share a process-wide key layout, and parse and compile allocate less.
- **Faster property access and calls.** Prototype-chain read caches for accessors and methods, a global variable read cache, a smaller dispatch loop, and cheaper host-call recording.
- **Temporal**, with every Temporal type, all ECMA-402 calendars, the time zone transition seam and Intl formatting of Temporal objects.
- **Next-edition language and library features:** explicit resource management (`using`, `await using`, `DisposableStack`, `AsyncDisposableStack`, `SuppressedError`), iterator chunks, windows, `includes` and `join`, `Iterator.zip` and `zipKeyed`, and `Atomics.pause`.
- **Intl for every CLDR 48 locale:** all numbering systems, collation tailorings with script reordering, `DateTimeFormat` in every ECMA-402 calendar, and dictionary word segmentation for Thai, Lao, Khmer, Myanmar, Chinese and Japanese. The engine package is about 11.2 MB with all locales embedded.
- **Full replay of host interaction.** Every object that crosses to .NET is numbered; host operations on handles, several realms, host-settled tasks, platform constructors, factory functions, legacy handlers and host-defined realms all replay. `JsRealm.NewFunction(..., runAgainInReplay)` marks host functions that run again in replay.
- **A host-owned job queue** (`IJsJobQueueHost`) and asynchronous module graph loading, with synthetic JSON and CSS modules, `import.meta` hooks, host error objects, stack capture, async stacks through host tasks, and a string-compilation policy.
- **Platform objects for Web IDL bindings:** brands and receiver checks, interface objects, legacy platform objects, host-defined globals, a window proxy, callback interfaces, namespaces, legacy factory functions, async iterables, inherited unforgeable members, and buffer sources created, read and written in place (including detaching and replay of host writes). `WhenReady` is public.
- **Engines on several threads:** an idle engine may be entered from any thread (only concurrent entry is refused), cross-thread `Terminate` and `Interrupt`, structured clone with a versioned byte format and host hooks, and shared memory and `Atomics` across engines.
- **Time zone offsets no longer depend on the operating system.** The default host reads an IANA tzdata 2025b database embedded in the engine (105 KB), so `Date`, `Intl` and `Temporal` give the same answers on Windows, macOS and Linux, including offsets with seconds and the far future (the zone's final rule). A host can still supply other rules through `IJsHost.TryGetTimeZoneOffset`.
- **A watchdog can stop a runaway microtask chain.** `Interrupt()` now also notices a chain of tiny jobs that queue each other (every job boundary is a stop check), drops the jobs the engine's own queue still holds when it ends a run, and replays to the same stop (record log event `Stop`). New `ScriptEngine.ClearInterrupt()` and `IsInterruptPending` withdraw and inspect a request that arrived too late. See "Stopping runaway script" in `docs/host-api.md`.

### Changed

- **Record log format 2.** Logs written by 1.1.x (format 1) are refused with a clear error; record again with this version.
- `Intl.DateTimeFormat` puts a plain space (U+0020) before the day period, as test262 expects, where CLDR 48 data has U+202F.
- Conformance follows the current ECMA-262 and ECMA-402 drafts: Annex B function targets and block functions, eval and catch scopes, cross-realm errors, legacy `caller`, module evaluation order, JSON modules, and `DataView` and `Promise.try` per the draft. The test262 suite at the pinned commit passes with no documented failures.

### Fixed

- A logical assignment statement on a plain binding no longer leaves the stack unbalanced.
- Host results and settled host tasks are charged against the allocation limit once, in recording and replay alike.

## [1.1.4] - 2026-12-05

### Fixed

- **The `Function` constructor checks that its body text is one function body.** The parameter text and the body text are each required to parse on their own (ECMA-262 20.2.1.1.1, CreateDynamicFunction), but body text that closed the function early, such as `new Function('a', '}); f(); (function(){')`, was accepted, and its trailing statements ran when the constructor was called. Such text now throws `SyntaxError` and runs nothing. The same applies to the generator, async and async generator function constructors. Upgrade if you build functions from text you do not fully control.

## [1.1.3] - 2026-12-04

### Fixed

- **The `oneecma` dotnet tool starts on any installed .NET 10 or later runtime.** The 1.1.2 tool package recorded the build machine's runtime patch (10.0.15) as its minimum, so `dotnet tool install -g RecursiveAI.OneEcma.Cli` succeeded on a machine with an earlier 10.0 runtime but `oneecma` then refused to start. The tool now asks for .NET 10.0.0 and rolls forward to the newest installed runtime, including later major versions. The libraries and the NativeAOT binaries attached to the release are unchanged.

## [1.1.2] - 2026-12-04

### Fixed

- **Time zones resolve on hosts without the legacy tz link names.** On a machine whose tz database lacks the "backward" links (stock Ubuntu 24.04 and later and the GitHub Actions `ubuntu-latest` image, without `tzdata-legacy`), `new Intl.DateTimeFormat('en-US', { timeZone: 'Asia/Kolkata' })` and Date local time in such a zone threw `RangeError`, because the system was asked only for CLDR's canonical id (`Asia/Calcutta`). The time zone source now tries a fixed order: the id as given, the other ids of the same CLDR entry in CLDR order (`Asia/Kolkata`, `Europe/Kyiv`, `America/Argentina/Buenos_Aires`, `Asia/Ho_Chi_Minh`, ...), then the Windows id. The identifier a script sees does not change; only the system id that supplies the offsets.
- **A real out-of-memory failure no longer reports the allocation limit.** When .NET could not allocate (an `OutOfMemoryException` from a host function, task or an uncharged engine allocation), the report said "Execution exceeded the allocation limit of N bytes" even far below that limit. It now reads "Execution ran out of memory: the process could not allocate more"; the kind is still `LimitKind.Memory`, script still cannot catch it, and the budget message appears only when `MaxAllocatedBytes` actually trips.

## [1.1.1] - 2026-11-05

### Fixed

- **`ScriptEngine.StripTypes` no longer joins statements that TypeScript keeps apart.** When an erased declaration (`type`, `interface`, `declare ...`, an overload signature, a type-only namespace, `import type`/`export type`, or an erased class member such as `declare x: T` or an index signature) sat between a line that ended without a semicolon and a line starting with `(`, `[`, a template or an operator, the blanked text let the next line continue the previous statement: `let x = f` / `type T = number` / `(g)()` ran as `f(g)()`. A `;` is now written over the first column of the erased declaration when it is needed (ECMA-262 12.10), and positions stay the same. A semicolon in the source is never erased any more: one that ends a declaration, or that guards the next line (`;[1, 2].forEach(...)`), stays in the output. A type-argument list at the end of a line before a `[` gets the same guard. See `docs/typescript.md`.

### Security

- **Long-string work is charged.** `===`, `==`, `<` and the other string comparisons, `Map` and `Set` keys, the default `sort`, `localeCompare` and `Intl.Collator.prototype.compare` now spend fuel in proportion to the length they scan (strings under 4,096 characters stay free), so a loop of long compares reaches the wall-clock poll: a 1 second limit ends a `s.localeCompare(s + 'a')` or `a === b` loop on 15-million-character strings within about 100 ms instead of seconds late.
- **Collation no longer takes unbounded memory.** A collation compare of two long strings charges the sort keys it builds (96 bytes per character) to `MaxAllocatedBytes` before it builds them, and gives the charge back when it ends. A compare that cannot fit ends in a memory-limit report; one that cannot finish in time (about 8 million characters together) ends in a step-limit or wall-clock report instead of running for tens of seconds.
- **Values a host hands to the engine are charged.** What a host function returns, a host task delivers, or a replay reads back from the log counts against `MaxAllocatedBytes` as it enters (strings, BigInts, arrays and objects by size), so a host function that returns large strings in a loop ends in a memory report instead of exhausting the process.
- **Out of memory is a limit, never a script error.** A .NET `OutOfMemoryException` from a host function, constructor, task or an uncharged engine allocation now ends the run with a memory-limit report; a script `catch` or `finally` cannot see it.
- **BigInt multiplication polls the clock about ten times as often.** Multiplication and `**` now split large operands (Karatsuba) into pieces of 128 KiB, so a squaring loop ends within about 50 ms of `WallClockMs` instead of 250 ms. The fuel charged is unchanged.

### Documentation

- The TypeScript examples import `RecursiveAI.OneEcma.Syntax`; the 1.1.0 note on closure-heavy loops gives the measured live-memory factor (about 1.1 times the limit on x64, under 2 times on arm64); `docs/runtime.md` says that cancellation throws `OperationCanceledException`, not `JsLimitException`.

## [1.1.0] - 2026-11-05

### Added

- **`ScriptEngine.StripTypes`** (with `TypeStripOptions` and `TypeStripResult`) turns TypeScript that uses only erasable syntax into JavaScript. Erased text becomes spaces and every line break and other character stays in place, so a line and column in the result is the same in the `.ts` source and reports need no source map. It erases annotations, type parameters and arguments, `as`/`as const`/`satisfies`/`!`, `interface`, `type` and `declare` declarations, overload signatures, index signatures, `implements`, access modifiers, `abstract` members, and `import type`/`export type`/inline `type` specifiers (an `import { type A }` keeps its side-effect import). `enum`, namespaces with values, constructor parameter properties, `import x = require()`, `export =`, `<T>x` casts and parameter decorators are refused, each with a report that names the construct and suggests the plain-JavaScript form. See `docs/typescript.md`.

### Security

- **The explanation of a failed run is bounded.** The traced replay that explains an uncaught error had no bound of its own, and a script that built a very large object while creating errors made it take minutes and gigabytes. Large objects are now previewed by their size, and the replay has a deterministic work budget: when it is spent, the plain report stands with `= note: explanation unavailable: the explanation exceeded its work budget`. The replay also honours the entry call's cancellation token. See `docs/runtime.md`.
- **Four more ways past the sandbox limits are closed.**
  - **Symbol registry:** `Symbol.for` charges each new registry entry (the key and the symbol) to the allocation budget before inserting it.
  - **Job queue:** every queued job and every promise reaction, with the result capability it keeps alive, is charged when it is made and given back when it runs; promises are charged when created. A loop such as `for (;;) Promise.resolve().then(() => {})` now ends in a memory-limit report.
  - **BigInt:** multiplication, division and remainder, `**`, shifts, bitwise operators, `toString(radix)`, `toLocaleString`, `BigInt(string)`, `parseInt` of long digit strings, `asIntN`/`asUintN` and BigInt-to-Number conversion now charge fuel in proportion to operand size before they run, and charge their results to the allocation budget. An operation that cannot fit in the remaining fuel never starts. Multiplication and `**` run in blocks and poll cancellation and `WallClockMs` between them, so a squaring loop ends within a fraction of a second of the wall-clock limit; division and conversion to digits of small numbers cannot be interrupted, so one of them above about 1.5 seconds of estimated work ends the run with a step-limit report instead.
  - **Closures and environments:** script and bound function objects (including classes and the lazily created `prototype` object), environment records, call frames that are not reused (arrow functions, generators and async functions keep theirs), arguments objects, generator objects, error objects with their captured stack, `WeakRef`, `Proxy`, RegExp compilation of script-built patterns and Intl objects are charged at estimates of their real size. A closure-heavy loop stops with live memory at about 1.1 times `MaxAllocatedBytes` on x64 and under 2 times on arm64 (see `docs/runtime.md`).
  - Code that makes many short-lived closures, errors or promises now spends the allocation budget faster than before, since the budget counts bytes requested, not bytes alive; see `docs/runtime.md` for the estimates.

### Documentation

- Corrected the 1.0.0 description of limits: fuel, memory and wall clock end the run with a report like any other error; call depth and string length throw a `RangeError` the script can catch (reported like any other error if it is not caught); cancellation works through a `CancellationToken`, and the call throws `OperationCanceledException` with no report.
- The README's `[JsExport]` example now sets up the host in `ScriptEngineOptions.Configure`, so the replay that explains a failure sees the same globals; `docs/js-export.md` shows top-level frames as `<top-level>` and notes that a `DefineAsync` handler's `JsonElement` is valid only until its first `await`.

## [1.0.1] - 2026-11-05

### Security

- **The allocation limit now bounds memory.** `EngineLimits.MaxAllocatedBytes` did not count array element storage, so scripts such as `new Array(1e9).fill(0)`, `Array.from({ length: 1e9 })` or an unbounded `push` loop could take gigabytes, or fail with a .NET `OutOfMemoryException`, before the limit fired. Growth that a script controls is now charged before the allocation happens, so one huge request ends in the usual memory-limit report: array storage (growth, `Array(n)`, `length`, `push`, `splice`, spread, rest, `concat`, `slice`, `flat` and the copying methods), typed-array and `ArrayBuffer` creation, resize, copy and sort, iterator results gathered into lists, `FinalizationRegistry` registrations, string building (`join` and `JSON.stringify` while they grow), and the property storage of objects that grow past 32 properties. An allocation .NET cannot satisfy is a `RangeError` or a memory-limit report, never an `OutOfMemoryException`. The limit still counts bytes requested, not bytes alive; see `docs/runtime.md`.

## [1.0.0] - 2026-10-27

First release. OneEcma is an interpreter for .NET implementing ECMA-262 / ECMAScript®. It is not affiliated with or endorsed by Ecma International.

### Added

- **Language and built-ins:** the ES2026 language (ECMA-262, 17th edition) in strict and sloppy mode, with Annex B, modules and dynamic import, generators, async functions and async generators, classes with private members, BigInt, `Proxy` and `Reflect`, typed arrays, `Atomics` (single agent), `Date` and iterator helpers. Pass rates on the pinned test262 are in the README; every failing test is documented with its reason. Temporal is a later edition and is not included.
- **RegExp:** our own backtracking engine with the `u` and `v` flags, lookbehind, named groups and Unicode properties, charged to the fuel limit at every backtracking step.
- **Intl (ECMA-402)** for `en-US`, `en-GB`, `es` (including `es-US`), `fr`, `de` and `pt-BR`, Gregorian calendar and Latin digits, generated from CLDR 48.0 and Unicode 17.0.0. Unsupported locales fall back to the default locale.
- **Source maps (ECMA-426):** reports about minified or generated code point at the original source.
- **Error reports:** rustc-style text reports and versioned JSON reports. The headline, `err.message` and `err.stack` are V8's wording and format. A run that fails is replayed with tracing to add where the failing value came from, the locals of each frame, "did you mean" suggestions drawn from what the object or scope actually holds, and async stacks stitched across `await`. A successful run pays nothing for this. A compact rendering is available for readers with limited context.
- **Record and replay:** every source of nondeterminism (clock, randomness, host-call results, job order, weak-reference observations) enters through `IJsHost` and is recorded, so a replay produces the same values, exceptions and report bytes.
- **Auto-repair:** off by default and syntax-only. A fix is applied only when it is the single plausible one and the result parses; fixes that could change meaning are suggestions. Applied repairs are listed first in the report and the repaired source is returned. See `docs/repair-table.md`.
- **Host API:** a low-level public API (`JsValue`, `JsObject`, `JsRealm`, callbacks, promises, modules, the job queue), the `[JsExport]` source generator for build-time marshalling that names the .NET member, argument path and types in boundary errors, and `JsonSchemaTools` for registering host functions from a JSON Schema. Exceptions cross in both directions with interleaved script and .NET frames.
- **Limits:** fuel, memory, wall clock, call depth, string length and cancellation, each ending in a report like any other error. The engine has no file, network, process or environment access of its own.
- **Command line:** `oneecma run`, `check` (every syntax and early error, optional `--repair`) and `repl`, with `--format json`, `--compact` and `--locals`.
- **Packages:** `RecursiveAI.OneEcma` (the engine, Intl included, no dependencies beyond the .NET base class library), `RecursiveAI.OneEcma.Generators` (analyzer-only) and `RecursiveAI.OneEcma.Cli` (the `oneecma` dotnet tool). NativeAOT binaries of `oneecma` for win-x64, linux-x64, linux-arm64 and osx-arm64 are attached to the GitHub release.

[Unreleased]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.7.0...HEAD
[1.7.0]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.6.0...v1.7.0
[1.6.0]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.5.0...v1.6.0
[1.5.0]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.1.4...v1.2.0
[1.1.4]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.1.3...v1.1.4
[1.1.3]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.1.2...v1.1.3
[1.1.2]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.0.1...v1.1.0
[1.0.1]: https://github.com/recursive-ai-oss/oneecma-csharp/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/recursive-ai-oss/oneecma-csharp/releases/tag/v1.0.0
