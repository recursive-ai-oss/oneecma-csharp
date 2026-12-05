# Record log (format version 1)

A record log holds everything a run took from outside the engine, in order, so the run can be replayed in a fresh engine and give the same values, exceptions and report bytes. Recording is on by default (`ScriptEngine.RecordLog`, or pass your own through `ScriptEngineOptions.Log`); it costs a few appends per host interaction and nothing per instruction.

## What is recorded

| Event | Recorded when | Payload |
|---|---|---|
| `Eval` (1) | `ScriptEngine.Evaluate` (outermost call) | source, file name |
| `Module` (2) | `EvaluateModule` | specifier |
| `Jobs` (3) | `RunJobs` | none |
| `Clock` (4) | `IJsHost.CurrentTimeMs` | kind byte; 0 = zigzag varint difference from the previous reading, 1 = raw double |
| `Mono` (5) | `IJsHost.MonotonicMs` read by script (`performance.now`) | double. Limit polling is not recorded: how often it runs depends on fuel, not on the script. |
| `Random` (6) | `IJsHost.NextRandom` | double |
| `ZoneId` (7), `Locale` (8) | first read of `TimeZoneId`, `DefaultLocale` | string |
| `ZoneOffset` (9) | `TryGetTimeZoneOffset` | zigzag varint offset in ms, flags byte (1 known, 2 daylight) |
| `Resolve` (10) | a module load request finished before `HostLoadImportedModule` returned (the default host's `ResolveModule` is one) | the load outcome: a kind byte, then its fields. 0 not found; 1 source (id, source text); 2 JSON module (id, JSON text); 3 synthetic module (id, count, then name and value per export); 4 failed (error kind, message); 5 failed with a value; 6 not data (the log is marked not replayable). Kinds 0 and 1 are the original `ResolveModule` payload |
| `LoadPending` (20) | `HostLoadImportedModule` returned without finishing the request | the request number |
| `LoadDone` (21) | the host finished a pending request: an entry call that continues loading, links and evaluates | the request number, then the load outcome |
| `MetaProps` (22) | `GetImportMetaProperties` | count, then key and value per property |
| `ImportAttrs` (25) | the first read of `SupportedImportAttributes` | byte 0 for "all", or 1, a count and the keys |
| `Csp` (23) | `EnsureCanCompileStrings` refused | byte 0 and the policy text, or byte 1 and the thrown value; an allowance writes nothing |
| `Import` (24) | `ScriptEngine.ImportModule` (an entry call) | the specifier |
| `AsyncTail` (26) | just before a callback entry call that continues host work started earlier | count, then per frame: function, source name, span start and end, position, flags (1 construct, 2 top level, 4 async, 8 has a type name) and the type name when flagged |
| `HostCall` (11) | a host function returned or threw | member name, outcome |
| `Settle` (12) | a host task settled | call id, outcome |
| `Weak` (13) | a weak-reference collection point | count, ids |
| `EntryEnd` (14) | an entry call ended | 0, or 1 and the headline of the error |
| `DefineFn` (15) | `DefineGlobalFunction` | name, length |
| `AsyncBody` (16) | `ScriptEngine.EvaluateAsyncBody` (outermost call) | source, file name |
| `Await` (17) | `ScriptEngine.Await(Async)` on the promise an earlier entry call returned | index of that entry call (the first is 0) |
| `Callback` (18) | .NET code calls a script function (`JsRealm.Call`, `ScriptEngine.Call`, the callbacks of `[JsExport]` methods) | function number, receiver, argument count, arguments (see below) |
| `CallbackEnd` (19) | the callback written as `Callback` inside a host function returned or threw | byte: 0 returned, 1 threw |

Outcome byte of `HostCall` and `Settle`: 0 value, 1 .NET exception (type name, full type name, message, frame count, then function, file, line per frame), 2 thrown script value, 3 opaque (the result is not data: a function, a host object), 4 task started (call id; `HostCall` only), 5 the error thrown by a callback of this call escaped the host function unchanged (no payload; `HostCall` only).

### Callbacks into script

Objects and functions that script hands to a host function are numbered in the order they are first seen: at the entry of every host function the engine numbers its receiver and arguments, and one level below, the members of plain objects and arrays (at most 1024 objects, at most 64 members looked at per object). A recording and its replay number them the same way, so a callback names its function by that number. The receiver and each argument of a callback are written as a kind byte, then either 0 and the value as data (as for host results), or 1 and an object number, so a callback that changes an object script passed in changes that same object in the replay.

A callback made while a host function runs is written as `Callback`, whatever happens inside the callback, and `CallbackEnd`, before the `HostCall` event of the host function. Replay does not run the host function: it reads the `Callback` events that come first, runs each one, and then reads the host call's outcome. If the outcome was opaque the host function runs live and is handed the results of those callbacks instead of calling script again. A callback made when no script is running (an event handler fired by the host, the continuation of an async host method after an `await`) is an entry call of its own: `Callback`, the events of its run, and `EntryEnd`; it counts in the entry numbering used by `Await` and `StopAfterEntry`.

Values are copied by structure: undefined, null, booleans, numbers (double), strings (UTF-8), BigInts (decimal text), arrays (length, then index and value of each element, so holes survive) and plain objects (key and value pairs in property order). An object met twice is written once and referred to by its creation index, so cycles and sharing survive. Anything else makes the result opaque; replay then calls the live host function, which must be defined (in `ScriptEngineOptions.Configure`).

## Encoding

Header: the four bytes `OERL`, then the version byte. Events follow back to back: one tag byte, then the payload. Integers are LEB128 varints (zigzag for signed), doubles are 8 bytes little-endian, strings are a varint (byte count shifted left by one, low bit set when the string holds a lone surrogate) and UTF-8, or WTF-8 (each lone surrogate as its own three bytes) when the low bit is set. A reader refuses another version, unknown tags (tags 16 to 26 and outcome 5 were added without a version change, so a reader from before them refuses logs that use them), truncation and values nested deeper than 64 levels with `FormatException`.

## Replay

`ScriptEngine.Replay(log, options)` builds a fresh engine whose host answers from the log and never touches the real host, then performs the recorded entry calls in order. Host functions are not executed: their recorded results are returned, so side effects of the .NET code do not happen again. The replay checks every event it reads against what the script asked for and stops with `ReplayResult.Divergence` when they differ; it also compares the outcome of each entry call with the recorded one.

A task started by a host function (`JsMarshal.FromTask`) becomes a pending promise in the replay; its `Settle` event, found between entry calls, settles it, so continuations run at the recorded place in the job order. The `Settle` event always follows the `HostCall` event that started the task, also when the task was already complete (a completed, faulted or cancelled task, or one that throws before it returns) and settled inside the call.

`Await` marks the awaited promise as handled in the replay, as the wait did in the recording, so the job queue treats a rejection the same way in both. A rejection the host sees through `Await`/`AwaitAsync` is explained from a replay of the whole log; when the promise was not returned by an entry call, the report says so. Timers are host-side: a host that fires timers by evaluating a script (`engine.Evaluate("fire()")`) replays exactly, because each firing is an entry call.

## The explanation budget

The traced replay that explains an uncaught error (and `Replay` with `Trace` on) has a budget of its own, on top of the limits of the recorded run (fuel, allocation, wall clock) and the host's cancellation token, which it also obeys. The budget is deterministic: it is counted, not timed, so the same run always gives the same report. Work counts one unit per traced operation, four per local previewed, and the number of keys the explainer lists; 500,000,000 units are allowed. Retained counts the entries the tracer keeps alive (a new property origin, object origin, global, filtered array or made date); 1,000,000 are allowed. An object with more than 200 own properties is previewed as `{ N properties }` rather than listed. When either is spent the replay stops with `ReplayResult.Divergence = "the traced replay exceeded its work budget"`; the explanation caller keeps the plain report and adds `= note: explanation unavailable: the explanation exceeded its work budget`. Nothing about the log changes.

## Messages

A value that a host builds in a worker with `ScriptEngine.Deserialize` and passes to a script callback is written into the `Callback` event as the bytes of its serialized form: the callback value kind byte is `2`, followed by a length-prefixed byte string (the persisted encoding of [structured-clone.md](structured-clone.md)). Kinds 0 (data) and 1 (an object script passed to a host function) are unchanged. A replay deserializes the bytes in its own realm, so the worker replays without the engine that sent the message. A message that carries shared memory or live host objects is not persistable and makes the log not replayable instead.

## Not replayable

The log is marked not replayable (`RecordLog.IsReplayable`, `NotReplayableReason`) when the run called a script function from .NET that script never passed to a host function (it has no number), or with a receiver or argument that is neither data nor such an object, or from a place where no replay could re-enter (script code that is not a host function, for example a validating wrapper made by the JSON-Schema helper), or used `JsRealm.Construct`, `SetProperty`, a second realm, a host task that settled with a non-data value or another promise, or sent or received a `SharedArrayBuffer` (memory another live agent writes: reason `it shares a SharedArrayBuffer with another agent, whose writes the log does not contain`), or when the log outgrew `MaxBytes` (default 8 MiB). A host that builds objects the script uses (data, `[JsExport]` installs) must do it in `Configure` so a replay rebuilds the same world.

## Size

A run with no host interaction logs its script source plus about 20 bytes. `Date.now()` in a loop costs 2 to 3 bytes a reading, `Math.random()` 9 bytes, a host call 3 to 12 bytes plus its data.
