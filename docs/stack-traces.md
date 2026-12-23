# `err.stack` and the frames of a report

`err.stack` follows V8's format and the engine matches Node's output on the differential corpus (`testdata/errors/cases.txt`, 213 snippets; `expected.json` is what Node v24.22.1 printed, recorded by `tools/errors-diff/record.js`). The report's `= stack:` line and the JSON `stack` array come from the same captured frames, so they never disagree with `err.stack`.

## Format

```
<Name>: <message>
    at <frame>
    at <frame>
```

- The header is `Name: message` (just `Name` when the message is empty). It is formatted when `stack` is first read, so a `name` or `message` set after construction shows, as in V8.
- At most `Error.stackTraceLimit` frames (default 10) are kept, innermost first, captured when the error object is created.
- A frame line is one of:
  - `at fn (file:line:col)` for a named function;
  - `at Type.method (file:line:col)` for a method call whose receiver has a class, where `Type` is the name of the constructor the receiver inherits (`String`, `Number`, `Boolean`, `Symbol`, `BigInt`, `Function`, a class name, `Object` for a plain object unless it has a `Symbol.toStringTag`);
  - `at new Fn (file:line:col)` for a construct call;
  - `at file:line:col` for top-level code and anonymous functions;
  - `at async fn (file:line:col)` for an async function that is suspended at an `await` behind the running frames;
  - `at Array.map (<anonymous>)` for a built-in function between script frames;
  - `at eval (eval at f (file:line:col), <anonymous>:line:col)` for code made by `eval` or `new Function`.
- The error constructors, `Array` and `Proxy` are left out of the trace of the error they create; frames of a subclass constructor are skipped up to the `new.target` of the construction.
- Columns count UTF-16 code units, 1-based.

## Positions

V8 reports a position inside the expression, not the start of the statement:

| Construct | Position |
|---|---|
| property read or method call `a.b` / `a.b()` | the property name `b` |
| property read `f().b`, `a?.x.b` (after a call or `?.` in the same chain) | the `.` or `?.` before the name |
| computed read `a[k]` | the `[` |
| method call with a reserved word as the name, `a.if()` (not `super`, `yield`, `await`) | the `(` |
| call `f()` | the start of the callee `f` |
| call of another expression `a[k]()`, `(a.b)()`, `a()()`, `this.#m()` | the `(` that follows the callee, skipping `)` and comments |
| binary operation, assignment, compound assignment | the operator |
| `new C()` | the `new` keyword |
| tagged template | the template |
| `yield` | the start of its operand |
| destructuring a value that cannot be unpacked into an object pattern | the first property key of the pattern |
| iterating (`for-of`, array spread) a value that is not iterable | the operand's own position: a property as above, the callee of a call, the operator of a binary, `??` (its right side) or assignment expression, else its start |
| array pattern over a value that is not iterable | the initializer's start (its `(` when parenthesized); the `=` of an assignment |

Each bytecode instruction carries one such position (`FunctionCode.Pos`); the frame's span (used for the report's underline) is the span of the failing expression and is kept separately.

## Where a value was thrown

`err.stack` says where an error object was **created**. The **throw site** says where a value left script, which is what a browser gives as
the line and column of an uncaught error. `JsException.ThrowSite` has it for every exception that leaves script, primitives included;
`JsPromise.ThrowSite` has it for a rejected promise. `JsRealm.TryGetErrorPosition` still answers where an error was created.

```csharp
try { engine.Evaluate("const e = new Error('x');\nthrow e;", "a.js"); }
catch (JsException ex)
{
    // ex.ThrowSite.Position is 2:1; the first frame of ex.Frames is 1:11.
}
```

| How the value got out | Throw site |
|---|---|
| `throw v` | the statement, also when `v` was created or caught elsewhere (`catch (e) { throw e }`) |
| an error the engine or a built-in raised | the operation or call that failed, the same place as its first frame |
| through `finally`, an iterator's `return`, or `await` of a rejected promise | unchanged |
| `generator.throw(v)` | the `yield` the generator is suspended at; the call itself when the generator has not started or has finished |
| through a built-in's callback, a getter, `yield*`, a module import | where the script inside threw |
| a rejected promise | the `throw` or failing operation of the async function, handler or executor, carried along promise chains; for `reject(v)` and `Promise.reject(v)`, that call |

A rejection has no position in Node, which shows where an error object was created, or nothing for another value. For an unhandled
rejection, `ScriptEngine` throws a `JsException` whose throw site follows the table.

In a report, when the throw is not where the error was created, the primary span is the `throw` ("thrown here") and a secondary label
marks the creation ("created here"); when the two are in different sources the creation is a note naming file, line and column. A thrown
value that is not an error has the `throw` as its position.

## Frames of a report

- Built-in frames (`Array.map`) appear in `err.stack` but not in the report; the report points at the script code that called them.
- A repeated frame (same function, source and line, consecutive) collapses to `fn (file:line) ×N` in the report line; `err.stack` and the JSON keep every frame.
- Top-level code is `<top-level>` in the report line and has `IsTopLevel` set; an anonymous function is `<anonymous>`.
- Async frames: when an async function is suspended at an `await` of a promise made by another async function, the awaiting function is stitched behind the bottom frame (`async main`). Only direct awaits are stitched.
- Proper tail calls are off by default so the caller stays in the trace (as in V8); `ScriptEngineOptions.ProperTailCalls` turns them on (the test262 runner does).

## Host frames, host tasks and source maps

- **.NET frames.** An error made from a .NET exception in a host function lists the .NET frames first, in the `stack` text and in the report (`at Ns.Type.Member (File.cs:38)`; without the line when the runtime has none, and just the member name on NativeAOT), then the script frames. The host function's own built-in frame is left out because the .NET frames stand for it.
- **Across host tasks.** A host function that returns a `Task` carries the script frames of its call in an `AsyncStackContext` (an `AsyncLocal`, so it flows through `await` in the host method). A callback into script made after an `await` lists those frames after the real ones as `at async fn (file:line:col)`, in `err.stack` and the report, so a failure in a callback shows what started the work. A host that moves work through its own queue calls `ScriptEngine.CaptureAsyncContext()` when it queues, and wraps the callback in `AsyncStackContext.Enter`. The frames are written to the record log before the callback entry call, so the replay that explains the failure builds the same frames. A callback made while the host function is still running (before its task is returned) is an ordinary nested call and is not stitched.
- **`CaptureStack`.** `ScriptEngine.CaptureStack` and `JsRealm.CaptureStack` return what `new Error().stack` would list, without a header, as structured frames and V8 text. Inside a host function the host function's own frame is left out.
- **Source maps.** `err.stack` and `CaptureStack` name original positions only after `ScriptEngine.UseStackSourceMaps(resolver)` (V8's default does not map). The resolver gives the ECMA-426 map of a script by the name it ran under; a frame with a mapping at its position prints the mapped source URL, line and column (`StackFrameInfo.Original` holds them; function names are kept as they are). A frame without a map or without a mapping there, native frames and .NET frames stay as they are. The mapping is a plain lookup (ECMA-426 12.1), the report's span mapping in `docs/source-maps.md` is separate. A replay does not carry the resolver; call `UseStackSourceMaps` again in `ScriptEngineOptions.Configure`.

## Differences from Node (documented, `testdata/errors/documented.txt`)

1. The frame at the call-depth limit differs: V8's limit depends on native stack left, ours is a fixed depth (10,000).
2. A derived constructor that returns without calling `super()`: V8 points at the parameter list, the engine at the body.
3. Class field initializers run inline (frame named after the field); V8 shows a synthetic `<instance_members_initializer>` frame.
4. `new Function` with a parameter list that closes early: V8's message is "Arg string terminates parameters early".
5. `await Promise.all(...)`: V8 stitches an `async Promise.all (index n)` frame; the engine does not.
6. A `for await` loop is reported at its binding by V8, at the `for` statement by the engine.
7. Assigning to `undefined` in strict code names the receiver `[object Object]` in V8's vm context, `#<Object>` in the engine.
8. A property read by `++`, `+=` or `delete` after a missing object is positioned at that property; V8 points at the object.
9. `new.target()` is positioned at the `(`; V8 points inside `new.target`.
10. A spread of an optional chain or a tagged template that is not iterable is positioned at the operand; V8 reports line 1, column 1.
11. Some operands of a failed iteration are worded or positioned differently by V8: a parenthesized logical or object literal in `for-of`, a `||` or parenthesized `++` operand, `const [a] = f().b`, a nested or `for` head array pattern, `yield* new C()` and `for await` over `new C()`.
