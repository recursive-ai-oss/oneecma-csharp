# Record log (format version 2)

A record log holds everything a run took from outside the engine, in order, so the run can be replayed in a fresh engine and give the same values, exceptions and report bytes. Recording is on by default (`ScriptEngine.RecordLog`, or pass your own through `ScriptEngineOptions.Log`); it costs a few appends per host interaction and nothing per instruction.

Version 2 replaced version 1 (a reader refuses a version 1 log): objects that cross between script and .NET are numbered by the engine, not only the functions a host function received, and every call .NET makes into the engine is an event.

## What is recorded

| Event | Recorded when | Payload |
|---|---|---|
| `DeferredMade` (54) | the delegate of a deferred data property is about to run, outside `Configure`, a global factory and another such delegate | the number of the definition (varint): 1 for the first one made in code a replay runs again, counting up |
| `Eval` (1) | `ScriptEngine.Evaluate` (outermost call) | source, file name |
| `Module` (2) | `EvaluateModule` | specifier |
| `Jobs` (3) | `RunJobs` | none |
| `Clock` (4) | `IJsHost.CurrentTimeMs` | kind byte; 0 = zigzag varint difference from the previous reading, 1 = raw double |
| `Mono` (5) | `IJsHost.MonotonicMs` read by script (`performance.now`) | double. Limit polling is not recorded: how often it runs depends on fuel, not on the script. |
| `Random` (6) | `IJsHost.NextRandom` | double |
| `ZoneId` (7), `Locale` (8) | first read of `TimeZoneId`, `DefaultLocale`, and the first read of each after a `HostDefaultsChanged` operation | string |
| `ZoneTransition` (40) | `TryGetTimeZoneTransition` | flags byte (1 known, 2 has a transition), then the transition instant as a double when flagged |
| `ZoneOffset` (9) | `TryGetTimeZoneOffset` | zigzag varint offset in ms, flags byte (1 known, 2 daylight) |
| `Resolve` (10) | a module load request finished before `HostLoadImportedModule` returned (the default host's `ResolveModule` is one) | the load outcome: a kind byte, then its fields. 0 not found; 1 source (id, source text); 2 JSON module (id, JSON text); 3 synthetic module (id, count, then name and value per export); 4 failed (error kind, message); 5 failed with a value; 6 not data (the log is marked not replayable); 7 a module built as a syntax tree (id, the tree's number in the log's tree list). Kinds 0 and 1 are the original `ResolveModule` payload |
| `LoadPending` (20) | `HostLoadImportedModule` returned without finishing the request | the request number |
| `LoadDone` (21) | the host finished a pending request: an entry call that continues loading, links and evaluates | the request number, then the load outcome |
| `MetaProps` (22) | `GetImportMetaProperties` | count, then key and value per property |
| `ImportAttrs` (25) | the first read of `SupportedImportAttributes` | byte 0 for "all", or 1, a count and the keys |
| `Csp` (23) | `EnsureCanCompileStrings` refused | byte 0 and the policy text, or byte 1 and the thrown value; an allowance writes nothing |
| `Import` (24) | `ScriptEngine.ImportModule` (an entry call) | the specifier |
| `AsyncTail` (26) | just before a callback entry call that continues host work started earlier | count, then per frame: function, source name (for the source of a forgotten module, a key `\0n`, n counting the sources forgotten), span start and end, position, flags (1 construct, 2 top level, 4 async, 8 has a type name) and the type name when flagged |
| `HostCall` (11) | a host function returned or threw | member name (see Member names), outcome |
| `Settle` (12) | a host task settled | call id, outcome |
| `Weak` (13) | a weak-reference collection point | count, ids |
| `WeakDeref` (41) | a `WeakRef.prototype.deref` found its target reclaimed between collection points | which `deref` call of the engine it was (the first is 1), the target id |
| `EntryEnd` (14) | an entry call ended | 0, or 1 and the headline of the error |
| `DefineFn` (15) | `DefineGlobalFunction` | name, length |
| `AsyncBody` (16) | `ScriptEngine.EvaluateAsyncBody` (outermost call) | source, file name |
| `Await` (17) | `ScriptEngine.Await(Async)` on the promise an earlier entry call returned | index of that entry call (the first is 0) |
| `Callback` (18) | .NET code asks the engine to do something that can run script: an *operation* (below) | kind byte, realm number, operands |
| `CallbackEnd` (19) | the operation written as `Callback` inside a host function returned or threw | byte: 0 returned, 1 threw, 2 ended by a resource limit (see Budgets) |
| `HostJob` (27) | the host that owns the job queue ran a job (`HostJob.Run`, `ScriptEngine.RunJob`) | job number |
| `ClearKept` (28) | `ScriptEngine.ClearKeptObjects` | none |
| `Config` (29) | first event of an engine whose host owns the job queue | flags: 1 owns jobs, 2 tracks rejections |
| `AwaitEnd` (30) | the wait named by the last `Await` ended with a value | 1 when the value is an object |
| `TreeEval` (32) | `ScriptEngine.Evaluate(Program, SourceText)` (outermost call) | the tree's number in the log's `Trees` list, the source name |
| `TreeAsyncBody` (33) | `EvaluateAsyncBody(Program, SourceText)` | tree number, source name |
| `Cell` (34) | `ScriptEngine.EvaluateCell(string, fileName)` | source, file name |
| `TreeCell` (35) | `EvaluateCell(Program, SourceText)` | tree number, source name |
| `Budget` (36) | the host opened a budget (`RunWithBudget`) | flags byte (1 fresh allocation count), fuel (zigzag), wall clock in ms (double), and the allocation limit (zigzag) when flagged |
| `BudgetEnd` (37) | the innermost open budget closed | none |
| `Deadline` (38) | the wall clock ran out inside a budget | the number of the deadline poll (varint), the limit in ms (double) |
| `Refused` (42) | an object guard (`JsRealm.GuardObject`) refused a change | the number of the question (varint, the first of the engine is 1), then what it threw (below) |
| `Cut` (49) | the wall clock, a cancellation or a stop request ended script under a host call where no other event says so | the place (varint: position shifted left by two; low bits 0 as the host function was about to call into the engine, 1 a stop check, 2 a built-in call), the cause (byte: 0 wall clock, 1 interrupt, 2 termination, 3 cancellation), and for the wall clock the limit in ms (double) |
| `CutState` (55) | the counts a replay cannot reach by itself: a limit left a host function with no budget open, after a `Cut` of the run (the function is not run by a replay); or calls the log does not hold moved a count since the last logged one, noted before the next call | five varints: the stop checks made, the fuel left in the current slice and beyond it, the bytes allocated, and the bytes allocated since the last look for a stop. A replay takes these values where the event stands: before an `EntryEnd`, or between entry calls. It refuses as damaged a count out of range (negative, except the two fuel counts, which an overshoot takes below zero; or past anything a run reaches), and it never takes back fuel, allocated bytes or stop checks that it has counted itself, so a count cannot give a replay more than its own limits allow |
| `HostStop` (48) | a stop token had fired when a host function ended; stands in place of its `HostCall` | the cause (varint): 0 wall clock (then the limit in ms, a double), 1 interrupt, 2 termination, 3 cancellation |
| `HostCharge` (45) | the host charged or gave back budget (`ChargeSteps`, `ChargeMemory`, `ReleaseMemory`) | a byte (0 steps, 1 memory, 2 memory given back), the amount (varint) |

Outcome byte of `HostCall` and `Settle`: 0 value, 1 .NET exception (type name, full type name, message, frame count, then function, file, line per frame), 2 thrown script value, 3 not data (the host function runs again in the replay; for a `Settle`, the task of a host function that runs again settles here), 4 task started (call id; `HostCall` only), 5 the error thrown by an operation of this call escaped the host function unchanged (no payload; `HostCall` only), 6 task started, and the host function runs again (call id; `HostCall` only), 7 absent (no payload; a legacy platform object's property handler found nothing, which is an answer and not an error; `HostCall` only), 8 a buffer, typed array or DataView that already has a number (its number; `HostCall` only), 10 a resource limit ended the host task (the limit kind as a byte, then the message; `Settle` only): the replay throws it there.

### Placed sources

A `PreparedSource` with a start position other than line 1, column 1, or a module with a stack name other than its id, is logged
like any other text. Where the file name (`Eval`, operation 10) or the module id (load kind 1) stands, the log holds the name shown
in stacks, U+0000, `@`, the start line, `:`, the start column and, for a module whose id differs from that name, U+0000 and the id.
A replay makes the source from these. Frames of an async context name their source by the same string.

### Member names

The member name of a `HostCall` is written once per log and then by number. The first use of a member in a log is the varint 0, the member's number (from 0, in order of first use) and the name as a string; every later use is the member's number plus one as a varint, which is one byte for the first 127 members. A reader builds the table as it reads. A definition read a second time (a scan that looks ahead and seeks back) sets the same entry again, so reading is idempotent; a reference to a number never defined is a `FormatException`. A log that is cut off before a member's first use is not readable from the middle: replay and skipping always read from the start.

### Writing

The log is written in chunks (256 bytes, growing fourfold to 64 KiB) that are joined into one array when the log is read or serialized, so recording never copies what it has already written. A host call whose answer is undefined, null, a boolean, a number or a short plain-ASCII string is written in one step once its member has a number.

### Objects that cross are numbered

An object or function that crosses between script and .NET gets a number, from 0, the first time it does. Both a recording and its replay cross at the same points, so both number the same objects the same way, and an event names an object by its number. Objects cross at:

- the creation of the engine (the global object of the first realm is 0) and of each realm (`CreateRealm`: its global object);
- the entry of a host function: its receiver and arguments, and one level below, the enumerable data members of plain objects and arrays (at most 64 per object);
- the result of a host function (same rule), and the promise it returns for a task;
- the result of every operation .NET performs (`Get`, `Call`, `Construct`, `Evaluate` and the rest below), of every entry call (`Evaluate`, `EvaluateAsyncBody`, `EvaluateModule`'s namespace) and of a wait (`Await`, through `AwaitEnd`);
- the value a host task settled with, when it fulfilled;
- the promise given to `IJsHost.PromiseRejectionTracker`, the function captured by `HostMakeJobCallback`, and the value a host reaction registered with `JsPromise.OnSettled` receives.

A recording writes the number on the object, so numbering never keeps an object alive. A replay has to hold an object for as long as a later event can name it, because the host may keep an object that script has dropped and hand it back later, when nothing else in the replay holds it. Before it starts, a replay therefore reads the whole log once and notes, for each number, the last event that names it: an object number as an operand (kind 1), a number inside data, the result of a `HostCall` or `Refused` (outcome 8), the error a host function threw (`HostCall` outcome 11) and the prototype of a recorded error. It holds the object until it has read that last name, and does not hold one that no later event names, with one exception: up to the last `Weak` event that lists a dead target, it holds every numbered object. Whether a `FinalizationRegistry` is still reachable decides whether its cleanup runs, a host may be all that reaches one, also through other objects, and the log does not say what the host kept. So a run in which a weak target died keeps as much alive up to that point as the recording's host ever held, and more: a host that counts or gives back memory as objects are collected sees none of them collected in the replay until then. A format change that writes an object number somewhere new has to add it to that reading.

What cannot be promised is when objects are collected: .NET decides that, and the replay runs at its own pace, may trace values, and does not run most host functions. So a host whose results depend on collection (a budget given back by a finalizer, a count of live wrappers) can still differ between a run and its replay. Weak references and finalization that script observes are not affected: the log says which targets died.

An object the host made (`NewObject`, `NewArray`, `NewHostObject`, `NewFunction`) is private to the host until it crosses. What the host does to a plain one before that (`DefineData` on a fresh event object) is not an event: when it crosses into script, as an argument of an operation, it is written as a snapshot of its data. A snapshot may hold numbered objects (`{ type: 'click', target: <wrapper> }`), which are written by number.

### Operations

Every call .NET makes that can run script is a `Callback` event: kind byte, realm number (0 is the first realm, then in creation order), then the operands of the kind. An operand is a *callback value*: a flag byte, then 0 and data, 1 and an object number, 2 for a value the log cannot carry, or 3 and a length-prefixed byte string for a delivered message (see Messages).

| Kind | Made by | Operands |
|---|---|---|
| Call (0) | `ScriptEngine.Call`, `JsRealm.Call`, the callbacks of `[JsExport]` methods | function, receiver, arguments |
| Construct (1) | `JsRealm.Construct` | constructor, arguments |
| Get (2), Has (4), Delete (5) | `GetProperty`, `JsRealm.Get`, `Has`, `Delete` | object, key |
| Set (3) | `SetProperty`, `JsRealm.Set` | object, key, value |
| DefineData (6), DefineAccessor (7) | `JsRealm.DefineData`, `DefineAccessor` | object, key, value or getter and setter, attributes |
| OwnKeys (8), GetPrototypeOf (9) | `JsRealm.OwnKeys`, `GetPrototypeOf` | object, flags |
| Eval (10) | `JsRealm.Evaluate` in a later realm; `ScriptEngine.Evaluate` from a host function | source, file name |
| CreateRealm (11) | `ScriptEngine.CreateRealm()` | none |
| CreateHostRealm (18) | `ScriptEngine.CreateRealm(JsGlobalFactory)` | none (the factory is host code and is never in the log) |
| PromiseResolve (12), PromiseReject (13) | `JsPromise.Resolve`, `Reject` | promise, value |
| PromiseResult (14) | `JsPromise.Result` of a settled promise whose result is an object | promise |
| PromiseOnSettled (15) | `JsPromise.OnSettled` | promise |
| ToStr (16), ToNum (17) | `ToDisplayString`, `ToNumber` of an object | value |
| WriteBytes (19) | `JsRealm.WriteBytes`; a host function's writable span, logged when the function ends (below) | object, offset, bytes |
| Detach (20) | `JsRealm.Detach` | buffer, detach key |
| ReleaseRealm (21) | `ScriptEngine.ReleaseRealm` | none (the event's realm number is the realm released) |
| HostDefaultsChanged (22) | `ScriptEngine.ReloadHostDefaults` | none (it applies to every realm; the event's realm number is 0) |
| GuardObject (23) | `JsRealm.GuardObject` | object |
| ForgetModules (24) | `ScriptEngine.ForgetModules`, `JsRealm.ForgetModules` | the module ids (a list of strings); only ids the realm had, and no event when it had none |
| SetImmutablePrototype (25) | `JsRealm.SetImmutablePrototype` | object |
| ReleaseRealmRunningJobs (26) | `ScriptEngine.ReleaseRealm` with `ReleasedRealmJobs.RunPromiseJobs` | as ReleaseRealm |

Kinds 21 and 26 are additive. Realm numbers are never reused. A replay drops or keeps a released realm's jobs and waiters as the recording did; running a
discarded `HostJob` writes nothing, and a module load for a released realm has no `LoadDone`.

Keys are strings. A target must be an object with a number; a plain object the host made and never handed over is private (above) and its operations are not events. `ToStr` and `ToNum` of an object the log cannot name are left out the same way.

An operation made while no script is running (an event handler the host fires, the continuation of an async host method after an `await`) is an entry call of its own: `Callback`, the events of its run, and `EntryEnd`; it counts in the entry numbering used by `Await` and `StopAfterEntry`. An operation made while a host function runs and no operation is running is nested: `Callback`, the events of its run, `CallbackEnd`, all before the `HostCall` of that host function.

### Buffer writes

A host function that fills a script's buffer (`crypto.getRandomValues`) writes through a span the engine cannot watch. `JsRealm.GetWritableBytes` and `GetWritableMemory` therefore note the object, and when the host function ends (returned or threw) the engine writes one nested `WriteBytes` operation per noted object, with the bytes the object covers at that moment, before the function's `HostCall` event. A replay performs them in order, like any nested operation, and does not run the function. A noted object that is detached or out of bounds then, or that is a buffer the host made and script never saw (it has no number), writes nothing. A noted object that script owns but the log cannot name (a `buffer` reached through a view) is written with an unnameable operand (callback value kind 2), so its host function runs again in the replay and the fill is done for real. A span taken outside a host function marks the log not replayable.

A host function whose result is a buffer, typed array or DataView that already has a number returns outcome 8 (the object's number), so the function that filled and returned its argument is not run again.

A host function that throws an error object of the engine (one inheriting from an `Error.prototype` of one of its realms) writes outcome 11, so it is not run again. The outcome is followed by a byte: 1, then the number of an error that has one; or 0, a byte that is 1 when `stack` is still to be formatted at its first read, and the error's recipe in the layout a guard's refusal uses (realm, prototype, own properties). The error takes the next object number, so the same object thrown again is written by number. `stack` is recorded without being read. Only an error that the function made during this call is written as a recipe, since script cannot have seen it: `NewError` with a built-in prototype, or `NewErrorObject` with another, and only where its stack frames are those of the point where it leaves the function (not so for one a nested host function made). The outcome is used only when the host made no other error during the call (for a numbered error, none at all), since a replay that does not run the function would not charge for them. Any other error, and one that holds what the log cannot carry (an accessor, a symbol key, a property that is not data, a non-extensible object, a prototype without a number) is outcome 3, as in recordings of earlier versions, which replay as before.

### Host functions that run again

Replay does not run host functions: it returns their recorded results, so their side effects do not happen again. Two things make the exception. A result that is not data (a function, a host object, a promise it made) cannot be copied, and an operand of a nested operation the log cannot carry (a function or wrapper the function made itself) cannot be rebuilt. For both, the replay runs the host function again, from the live host's code in `ScriptEngineOptions.Configure` (outcome 3, or 6 for a task). While it runs, each call it makes into the engine is matched with the next event of the log, performed for real with the host's own arguments, and its end checked; so a host function that builds a wrapper, installs it in a new realm and calls a callback with it replays in step. A host function that runs again must make the same calls in the same order as in the recording.

### Deferred data properties

The delegate of a property made with `JsRealm.DefineDeferredData` is part of the host's world, like a global factory: the definition is not
an event, and neither is anything the delegate asks of the engine. That the delegate runs is one (`DeferredMade`), because .NET code that a
replay does not run can be what needs the value. A replay runs the delegate when its script reaches the value, or, meeting the event
first, right there. A definition made elsewhere has no number; if its value is made, the log is marked not replayable.

### Platform members

The members of platform objects are recorded like host functions, and a replay runs them again instead of using the recorded answer, because what they read lives in the host (the DOM a script has been changing), which a replay rebuilds only by running the same members in the same order:

- operations, attributes (getters and setters), static members and namespace members defined with `JsInterface` and `JsNamespace`;
- interface constructors (`JsInterfaceDefinition.Constructor`, including `[HTMLConstructor]`-style ones that read `new.target`) and `[LegacyFactoryFunction]` functions; the host call is named `<Interface> constructor` and its receiver is `new.target`;
- every question the engine asks a `JsLegacyPlatformHandler`: `<Interface> indexed property check`, `... indexed property getter`, `... indexed property setter`, `... supported property indices`, `... named property check`, `... named property getter`, `... named property setter`, `... named property deleter`, `... supported property names`. A getter that finds nothing is outcome 7. The lists are arrays of numbers or strings;
- a function made with `JsRealm.NewFunction(name, length, function, runAgainInReplay: true)`, for host state kept by an ordinary function (a registry the script fills in).

The recorded outcome of a member that runs again is skipped, not compared: the host must be deterministic given its arguments, the engine and the recorded host interfaces (clock, randomness, tasks). A member that starts a task keeps the task rules above (the replay does not start the task again). What the replay tracer and the explainer read from host objects is neither recorded nor read from the log, so an explanation never asks the host a question the recording did not.

`CreateRealm(JsGlobalFactory)` is an operation (kind 18). Made inside a host function it forces that function to run again, and the replay calls the factory the host passes then; made by the host between entry calls, the replay uses `ReplayOptions.CreateGlobal` as the factory (the one factory the recorded run used for its realms). What the factory does to the engine is not logged.

### Tasks

A task started by a host function (`JsMarshal.FromTask`) becomes a pending promise in the replay; its `Settle` event, found between entry calls, settles it, so continuations run at the recorded place in the job order. The `Settle` event always follows the `HostCall` event that started the task, also when the task was already complete (a completed, faulted or cancelled task, or one that throws before it returns) and settled inside the call. A host function that a limit or a stop request ends without an event of its call (no budget open) leaves nothing of its task in the log, since the replay never starts it: no `Settle` is written and nothing of its result is charged. The promise settles in the recorded run as any other. Where script may hold it (the function had passed the engine a value the log cannot hold after starting the task), where it is rejected (the host may hear of that), or where the task reaches a limit of its own that ends a run, the log is marked not replayable. Where a stop token ended the function, the promise stays pending.

A task that settles with something that is not data (a wrapper, a function, another promise, an error object the host made) is written as `Settle` outcome 3. Its host function then runs again in the replay, starts its task for real, and the replay waits for it at the recorded settlement and settles the promise the way the recording did (running the task's own continuations on the engine's thread). Calls the host's continuation makes into the engine while it is waited for are not made again: the log has them as entry calls.

### Jobs

A host that owns the job queue (`IJsJobQueueHost`) gets every promise job as a `HostJob`; the engine numbers them in the order it queues them. Running one is an entry call: `HostJob`, the job number, the events of its run, `EntryEnd`. A replay's engine has no host: it keeps each job it queues and runs the one the log names, so the host's own order (its FIFO of promise jobs and microtasks) is the log's order. The first event of such a log is `Config`. A module load the host finished later is handed to the host as a job of kind `ModuleLoad` (`IJsJobQueueHost.EnqueueModuleLoadJob`) when the host pumps; running it is the `LoadDone` entry of the log, not a `HostJob` event, so a web host's loop drives loads like any other task. `ClearKeptObjects` is an entry call as well. The weak-collection point after each job is the usual `Weak` event.

### Stops

Before a conversion of a number of more than 10,000 digits (see runtime.md) the recording writes a `LongConversion` event (tag 46, no payload). A replay that reaches such a conversion without finding it was recorded by an earlier version, which charged and polled differently, and reports a divergence.

Where a suspended function goes on differently than it did in earlier versions, the recording writes a `Resumption` event (tag 47, no payload). These are an `await` whose value cannot be turned into a promise (its `constructor` getter throws), which now throws at once, a generator whose `next()`, `throw()` or `return()` is refused for the stack or the call depth before its body runs, which now stays suspended, and a `yield*` reached after the function handled a `throw()`, a `return()` or a rejected `await`, which now starts with `next()`. A replay that reaches such a place without finding the event was recorded by an earlier version, and does what that version did: the exception is thrown by a job of its own, and `yield*` goes on with the earlier resumption. It does not diverge.

In the same way, an async `yield*` that an inner `return()` completes (`done` is true) returns the value without awaiting it, and writes a `DelegatedReturn` event (tag 50, no payload). A replay that does not find the event awaits the value, as earlier versions did.

When `Interrupt()` or `Terminate()` ends a run, the recording writes a `Stop` event (tag 31) just before that entry call's `EntryEnd`: a varint holding the number of the stop check that fired shifted left by one, low bit set for a termination. Stop checks are counted per engine at every fuel refill, job boundary of the engine's own queue, entry call and polling built-in. A replay is never asked to stop by a thread: at each check it looks at the next event, and when that is a `Stop` whose number has been reached it throws the same limit. A host also makes calls that the log does not hold, such as making text of a primitive or a wait that looks for a stop request. They count stop checks and may bill memory, so where one moved a count, the recording writes a `CutState` between entry calls, before the next logged call: the number in `Stop` is then the same in the replay, and so are the bill and the steps left. Recordings made by 1.7.0 and earlier have no such event, and a stop or a memory limit after such a call may replay elsewhere. A stop found at a check inside a host call marks the log not replayable. One found by the event loop between entry calls stands between them in the log: the replay ends the run there, with the same limit, and drops the queued jobs.

When the request came from `InterruptKeepingJobs()`, the entry call that ends for it (whichever event names the stop: `Stop`, `NativeStop`, `HostStop`, `Cut` or a `Settle`) is followed, inside that entry call, by a `JobsKept` event (tag 51, no payload); after a `Stop` found between entry calls it follows that `Stop`. A replay that finds it keeps the queued jobs, and without it drops them, as recordings of earlier versions expect. Where the request was for both forms at once, or the engine was terminated, there is no event.

The wall clock and cancellation can also end an event loop while it waits for host work, with no entry call running. The recording then writes a `WaitEnded` event (tag 52) where the loop ended, between entry calls: the kind of limit (byte: the value of `LimitKind`, `WallClock` or `Cancelled`), then its message (a string). A replay ends the run there with that limit and goes on with what follows. A recording without the event, made by an earlier version, replays as before. A wait inside a host function or a host task belongs to that call and writes no such event; where the host was making a call on another thread when the loop ended, the log is marked not replayable. A pump that leaves queued host work behind because its token is cancelled writes the same event, whether or not it would have waited.

A call of a built-in also looks for a reason to stop (see runtime.md), at a time the work done does not decide, so these looks are not numbered among the stop checks. When one ends a run by a stop request, or by the deadline while a budget is open, the recording writes a `NativeStop` event (tag 43): a varint holding the number of the built-in call shifted left by two, with the low bits 0 for the deadline (then the limit in milliseconds, a double), 1 for an interrupt and 2 for a termination. Built-in calls are counted from the start of the entry call, so reads the host makes between entry calls do not move the numbers. Those made while a host function runs, or by the engine while it builds a report or traces, are excluded, since a replay does not make them. A replay throws the same limit at the call with that number.

A host function may watch `ScriptEngine.StopToken`, which is not recorded. When the token has fired by the time the function ends, the recording writes `HostStop` (tag 48) instead of the function's `HostCall`, after the events of whatever the function did in the engine; a task the call started is not logged. A replay that reaches it performs those events without running the function (also a platform member, which it would otherwise run) and throws the limit there: a cancellation ends the entry as `cancelled`. Where the events of the call cannot be performed without the function (it opened a budget, or a limit or a stop cut short an operation or a charge of its own), the recording marks the log not replayable. The stop is not one of the numbered stop checks. A task whose token fired after its call returned ends in `Settle` outcome 10, or in nothing when its promise stays pending.

**Stack.** How deep calls can nest on the host stack depends on the thread and on how the runtime compiled the code, not on the script. The places that ask (native code re-entering script, each level of `Agent.Descend`, `join`) are numbered from the start of the entry call, excluding what a replay does not run and what the engine does to build a report or trace. When the answer is no, the recording writes a `StackOut` event (tag 44): three varints, that number, then the built-ins called and the depth of calls (script functions, and the levels of built-ins and proxies) at that point. A replay compares the last two with its own and reports a divergence when they differ, so that a count that went wrong does not end it quietly somewhere else. A replay answers no at the same number, however much stack it has. A replay whose own thread runs short before that number starts again on a thread with a large stack. Where the place is inside an operation a host function made (a callback into script), the event stands between that operation's `Callback` and `CallbackEnd`, so recursion through host functions replays too. The numbers of such an operation, and its count of built-ins, start at the operation: what the host code itself asked of the engine since it was called is not in the log, and a replay does not do it. Every way through the engine makes the same numbered checks, whether a short cut or the call it stands for, compiled, interpreted or traced, and however much stack is free. Where a refusal cannot be numbered (before a legacy platform handler or a rejection tracker is called, in a structured clone, and in a parse or compilation on a platform without threads), the recording marks the log not replayable, and a replay that is refused there starts again on a larger thread.

`EngineLimits.MaxNativeDepth` is not in the log. Released versions up to 1.6 bounded it at 120 by default: a recording of theirs that ended at that limit, reached by a built-in or a host function calling back, replays to the same end with `MaxNativeDepth = 120` in `ReplayOptions.Limits`, and without it the replay goes further than the log and reports a divergence.

### Limits met under a host call

The wall clock and cancellation do not follow from the work done. Where one of them ends script while a host function runs, and no budget's `Deadline` event says where, the recording writes `Cut` (tag 49) at that place, among the events of the host call:

- as the function was about to call into the engine (`Call`, `Construct`, `Evaluate`, `Get`, `Set`; a `Stop` request found there is written too). The call itself is not logged. The engine looks here because a call of a short function spends no fuel and makes no built-in call, so a host loop of them would otherwise meet no limit;
- at a numbered stop check inside script the function called (every fuel refill, and so every charge that causes one), numbered from the start of the entry call;
- at a built-in call inside that script, numbered as for `NativeStop`.

A replay ends the run at that place and does not end by its own wall clock while a `Cut` is still ahead, or a budget's `Deadline` of the same entry call, so a call without an end is cut in the replay too. A function that the limit passed through is not run; its recorded calls are performed. A function that runs again (a budget, a platform member) makes its calls and meets the `Cut` in turn. The recording marks the log not replayable when a function caught such a limit and went on while no budget was open, and when a BigInt operation too long for the time left is refused inside a host call.

### What a replay does not follow

In these cases the log is not marked and a replay can report a divergence or go on past the point where the recorded run ended:

- a cancellation, or the engine's own wall clock, met by script outside any host call (a plain loop). A replay stops only by a wall clock of its own, and not at all for a cancellation. The same goes for a later entry call of an engine whose wall clock is spent: the recorded call fails at once, and a faster replay can run it. The same holds after a function with a budget of its own swallowed a cancellation, and with a host job queue;
- the wall clock running out inside work of the host that the log does not hold, such as `Serialize` or `ToDisplayString` of a very large BigInt, which also moves the numbers of later stop checks.

### Object guards

The guard is host code and is not in the log. `GuardObject` is an operation, so a replay guards the same objects (in `Configure` it is
not logged: `Configure` runs again). Every change script attempts to a guarded object is a question, numbered from 1; only refusals
are written, as `Refused` events. A replay counts the questions and, when the next event is a `Refused` with the current number,
throws what it says. Allowed changes write nothing.

What was thrown starts with an outcome byte of `HostCall`: 1 a .NET exception, 2 a thrown value that is data, 8 an object by its
number; or 9, an error the guard created, which the replay creates again at the same point, so that it has the same stack: realm
number (varint); byte 0 and the built-in error type name, or byte 1, the prototype's number and the platform error name (empty for
none); property count; then per own property its name, attribute byte and value.

### Budgets

A host's own charge is an event of its own, written before it is applied, between entry calls or among the events of the host function that made it. A replay that does not run that function makes the charge where the event stands; one that does checks the function's charge against it. A host function in which a charge failed runs again if it returns at all, since it must have caught the limit.

A budget opened between entry calls brackets the events of those calls with `Budget` and `BudgetEnd`; a replay opens and closes it at the same points, so fuel and allocation limits are reached at the same instruction. A budget opened by a host function is written inside that call's events, and the function runs again in a replay (outcome 3), like one whose result is not data.

After an engine has opened a budget, a limit can end one call without ending the engine's work, and the host function may catch it. So when a limit leaves an operation made by a host function, the operation ends with `CallbackEnd` byte 2, and that host function's `HostCall` has outcome 3, also when the limit passes on through it.

The wall clock does not follow from the work, so inside a budget the log notes where it ran out. Deadline polls (each fuel refill, and each poll of a long built-in) are counted per engine while a budget is open; a `Deadline` event holds the number of the poll that fired. A replay sets no deadline of its own for a budget and throws at that poll. A limit that runs out while script is blocked in a wait marks the log not replayable.

## Encoding

Header: the four bytes `OERL`, then the version byte. Events follow back to back: one tag byte, then the payload. Integers are LEB128 varints (zigzag for signed), doubles are 8 bytes little-endian (a number that is a whole 32-bit integer and not negative zero is written as value kind 11, `Int`, and a zigzag varint instead, so counts and codes take one or two bytes), strings are a varint (byte count shifted left by one, low bit set when the string holds a lone surrogate) and UTF-8, or WTF-8 (each lone surrogate as its own three bytes) when the low bit is set. Values are copied by structure: undefined, null, booleans, numbers (double), strings (UTF-8), BigInts (decimal text), arrays (length, then index and value of each element, so holes survive), plain objects (key and value pairs in property order) and, inside the operands of operations only, an object number. An object met twice is written once and referred to by its creation index, so cycles and sharing survive. A reader refuses another version, unknown tags (tags 16 to 38, outcomes 5 to 8 and operation kinds 18 to 20 were added without a version change, so a reader from before them refuses logs that use them), truncation and values nested deeper than 64 levels with `FormatException`.

## Replay

`ScriptEngine.Replay(log, options)` builds a fresh engine whose host answers from the log and never touches the real host, then performs the recorded entry calls in order. Host functions are not executed (except as above): their recorded results are returned. The replay checks every event it reads against what the script asked for and stops with `ReplayResult.Divergence` when they differ; it also compares the outcome of each entry call with the recorded one.

`Await` marks the awaited promise as handled in the replay, as the wait did in the recording, so the job queue treats a rejection the same way in both. A rejection the host sees through `Await`/`AwaitAsync` is explained from a replay of the whole log; when the promise was not returned by an entry call, the report says so. Timers are host-side: a host that fires timers by calling the engine (`engine.Evaluate("fire()")`, or `Call` on the timer's function) replays exactly, because each firing is an entry call.

What `ScriptEngineOptions.Configure` does runs again in a replay and is not logged: build the world a script uses there (globals, host objects, realms the page starts with, `[JsExport]` installs).

## The explanation budget

**Allocation accounting across a host call.** A replay does not run a host function (unless it runs again, see above), so the allocation limit must see the same bytes in both runs. A host call is charged once, from the value it returns (`ValueCodec.Charge`). While a host function that a replay does not run is executing, the engine's allocation charges for objects the host builds through the public API (`NewObject`, `NewArray`, interface instances) are skipped, and the replay charges nothing for building the decoded value. A function that runs again in a replay charges as usual in both. The same holds for a value a host task settles with (the conversion that builds it is not charged, the settled value is, once) in the recording and the replay. The log format is unchanged.

A string that is still held in parts when it crosses between a host and script is handed to script as one plain string in the recording, since that is what a replay reads from the log. A returned value is covered by the charge for the host call, and the copies of an operation's string arguments are written as a memory `HostCharge` before the operation. The first read of such a string by a host function writes a memory `HostCharge` too.

The traced replay that explains an uncaught error (and `Replay` with `Trace` on) has a budget of its own, on top of the limits of the recorded run (fuel, allocation, wall clock) and the host's cancellation token, which it also obeys. The budget is deterministic: it is counted, not timed, so the same run always gives the same report. Work counts one unit per traced operation, four per local previewed, and the number of keys the explainer lists; 500,000,000 units are allowed. Retained counts the entries the tracer keeps alive (a new property origin, object origin, global, filtered array or made date); 1,000,000 are allowed. An object with more than 200 own properties is previewed as `{ N properties }` rather than listed. When either is spent the replay stops with `ReplayResult.TraceBudgetExceeded` set and `Divergence = "the traced replay exceeded its work budget; replay with ReplayOptions.Trace off"`. That is not a divergence of the run: a long loop uses the budget up, and a replay with `Trace` off, which has none, goes to the end. To tell the two apart, look at `TraceBudgetExceeded`. the explanation caller keeps the plain report and adds `= note: explanation unavailable: the explanation exceeded its work budget`. Nothing about the log changes.

## Messages

A value that a host builds in a worker with `ScriptEngine.Deserialize` and passes to a script callback is written into the `Callback` event as the bytes of its serialized form: the callback value kind byte is `3`, followed by a length-prefixed byte string (the persisted encoding of [structured-clone.md](structured-clone.md)). Kinds 0 (data), 1 (an object script passed to a host function) and 2 (not carried) are as above. A replay deserializes the bytes in its own realm, so the worker replays without the engine that sent the message. A message that carries shared memory or live host objects is not persistable and makes the log not replayable instead.

## Not replayable

The log is marked not replayable (`RecordLog.IsReplayable`, `NotReplayableReason`) only when:

- the stack of the host's thread ran out in a host function's own code, outside any operation it made, or outside every entry call (elsewhere the point is logged, see Stack);
- an operation made outside any host function names an object the host made itself that script never received and that is not plain data (a `NewHostObject` wrapper or `NewFunction` function it calls or passes), because the replay has no such object. Made inside a host function, the same operation makes that function run again instead;
- the host calls into the engine from code the engine ran outside a host function: a job callback hook, a promise reaction registered with `JsPromise.OnSettled`, the `unhandledrejection` hook. The call is not made again by a replay, which has no host code to run there;
- a property key is a symbol (operations take string keys);
- `CreateRealm(JsGlobalFactory)` is called between entry calls and the replay has no `ReplayOptions.CreateGlobal` (the replay stops with a divergence naming it);
- the host waits (`Await`) for a promise no entry call returned and gets an object, which cannot be numbered at a replayable point;
- a host function made a nested `EvaluateAsyncBody`, `EvaluateModule`, `RunJobs` or `Await` (these are entry calls only);
- the run sent or received a `SharedArrayBuffer` (memory another engine can change, which no log holds);
- the host guarded an object it made itself that script never received;
- an object guard threw a value a replay cannot make again (see Object guards), or ended the run with a limit or cancellation;
- the log outgrew `MaxBytes` (default 8 MiB), or the process ran out of memory.

## Size

A run with no host interaction logs its script source plus about 20 bytes. `Date.now()` in a loop costs 2 to 3 bytes a reading, `Math.random()` 9 bytes, a host call 3 to 12 bytes plus its data, an operation 6 to 12 bytes plus its data.

## Trees

The events `TreeEval`, `TreeAsyncBody`, `TreeCell` and load kind 7 name a syntax tree by its number in the in-memory `RecordLog.Trees` list; the tree itself is not part of the byte encoding. Replaying a log in the same process uses that list. A log read from bytes has no trees, so its replay stops with a divergence that names the syntax tree.

The list keeps its trees alive, so their source counts against the log's limit: 2 bytes per UTF-16 code unit, once per distinct tree, in a budget of its own of `MaxBytes`. Past it the log is not replayable and keeps no trees.
