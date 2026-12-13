# Programs built as syntax trees

A host that already holds a program as a tree (a compiler front end lowering another language, a code generator) can hand it to the engine without writing JavaScript text. The tree is built with `RecursiveAI.OneEcma.Syntax.SyntaxFactory` and run with `ScriptEngine.Evaluate(Program, SourceText)`. Everything else behaves as it does for parsed text: strict and sloppy rules, early errors, limits, `err.stack`, reports, record and replay, fast and friendly mode.

## Public surface

- `SyntaxFactory`: one static method per node kind, named after the node (`Function` and `Class` for function and class nodes). Inputs are syntactic only: children, names, literal values, flags and a `Span`. Scopes, bindings and derived flags are never passed in; the engine computes them. Every expression takes `parenthesized = false`; nodes that can carry host data take `hostData = null`.
- `ScriptEngine.Evaluate(Program, SourceText, ct)`, `EvaluateAsyncBody(Program, SourceText, ct)`, `EvaluateCell(Program, SourceText, ct)`, `ScriptEngine.Check(Program, SourceText, ParseGoal, ct)` (goals `Script`, `Module` and `AsyncFunctionBody`; `Eval` throws `ArgumentException`), and `JsRealm.Evaluate(Program, SourceText, ct)`.
- Modules: `HostModule(id, Program tree, SourceText original)` and `InMemoryModuleHost.Add(id, tree, original)`; a `ModuleLoadRequest` can be completed with one.
- Host data: `FunctionNode.HostData`, `ClassNode.HostData` and `PropertyDefinition.HostData`, read back with `JsRealm.TryGetHostData(value, out data)` and `JsRealm.TryGetClassMembers(constructor, out members)`.
- `JsRealm.TryGetErrorPosition(error, out StackFrameInfo)`: where an error value was created.
- `ScriptEngine.EvaluateCell(string source, string fileName, ct)`: the text form of a cell.

## Spans and source identity

A span is a pair of offsets into the caller's original text, which the call names with a `SourceText` (its `Name` is what reports and `err.stack` show). There is no source map. Each call names its own text, so two compiles of trees can come from different files, and a tree built once can be run again with another `SourceText`. A built tree is never changed by the engine, so it may be evaluated any number of times.

Every span must lie inside the text, and spans of siblings should be in source order; a tree whose spans are scrambled is still run, with positions as given.

## Validation

The engine does not trust the tree. It writes the tree as JavaScript text (iteratively, so tree depth cannot overflow the stack), parses that text with the real parser, which runs scope analysis and every early error, and then walks the built and parsed trees together. If their kinds, children or literals differ, the call fails with a report at the built node ("tree shape"). Otherwise the parsed tree's positions are replaced by the built spans, so every report, stack frame and breakpoint-style position refers to the original text.

Diagnostics found this way are mapped to the span of the innermost built node that holds the problem. They carry no suggested fixes and no recovery information. Before writing, a cheap pass refuses error nodes, shared (duplicated) nodes, spans outside the text, invalid names and literals, a node in a position that cannot hold its kind, and a program whose `IsModule` does not fit the goal.

Rules of the writer worth knowing:

- Parentheses are added only where precedence or the `parenthesized` flag needs them. A unary operator directly before `**`, and `??` mixed with `||` or `&&`, are refused, as the parser refuses them.
- A string-literal statement is a directive only when its `directive` text is given; otherwise it is written parenthesized.
- A few things the text grammar rejects cannot be expressed in a tree, because the tree has no place for them: legacy octal literals and escapes under strict mode, numeric separators errors, escaped keywords, an unterminated regular expression. A tree never carries them.

## Host data

Function, class and class-member nodes can carry an opaque `object? HostData`. `JsRealm.TryGetHostData(value, out data)` returns it for a function or class value. A class constructor reports the class node's data (an explicit `constructor` method's own data is ignored). `TryGetClassMembers` takes the class value, lists the methods, accessors and fields that carry data as `ClassMemberInfo(Name, IsPrivate, IsStatic, Kind, HostData)`, and `Kind` is `Method`, `Getter`, `Setter` or `Field`. Members without data are not listed. Nothing is observable from script, and there is no hook on property writes.

## Async script cells

`EvaluateCell` runs a cell the way a notebook or a REPL does: the text or tree is an async function body (`await` and `return` are allowed at top level), the call returns a promise, and its declarations (`var`, `let`, `const`, functions, classes) go into the global environment and persist for later cells. The completion value of the last expression statement is the promise's value, unless `return` gives another. A redeclaration that conflicts with an earlier cell is thrown synchronously from the call; an error in the body rejects the promise.

## Error positions

`JsRealm.TryGetErrorPosition(error, out frame)` returns the top frame recorded when an error object was created: `Source.Name`, `Position`, `Span` and `Function`, in the coordinates of the original text for built trees. It is `false` for values that are not errors created by the engine.

## Record and replay

A tree run is recorded as `TreeEval`, `TreeAsyncBody`, `Cell` or `TreeCell` (see [record-log.md](record-log.md)). The log keeps a reference to the tree, so an in-process `Replay` of the log re-runs it. A log read back from bytes has no trees; replaying it stops with a divergence that names the "syntax tree". Running trees in a second realm marks the log not replayable.
