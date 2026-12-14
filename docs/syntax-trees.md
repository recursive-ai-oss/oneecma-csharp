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

The engine does not trust the tree, and it never writes it as text. A cheap first pass refuses error nodes, shared (duplicated) nodes, spans outside the text, invalid names and literals, a node in a position that cannot hold its kind, and a program whose `IsModule` does not fit the goal. Then one analysis walks the tree the way the parser's actions run: it declares each name where the parser would, checks each identifier in the context the parser had, closes each scope where the parser closes it, and runs every early error of ECMA-262 (declarations and redeclarations, strict-mode rules, labels, `break` and `continue`, `return`, `super`, `new.target`, private names, class element rules, parameter lists, assignment targets, template and RegExp literals, module import and export rules). The result is an analyzed copy with the scopes, bindings, strictness and the uses-`arguments`/`this`/direct-`eval` flags the parser would have worked out, carrying the built spans, parenthesization and host data. Nodes that need no analysis result are shared with the caller's tree, which is never changed, so it can be compiled again.

The declaration rules, identifier rules, parameter-list rules and private-name rules are the parser's own code, shared by both; the remaining rules are written once for the tree and checked against the parser (below). A tree that is too deep ends in a depth-limit report like the parser's, and long left-leaning chains of operators, member accesses and calls are walked without recursion.

Diagnostics are reported at the span of the node that holds the problem, or at the keyword or operator inside it when the original text shows where that is. They carry no suggested fixes and no recovery information. A tree that no parser could produce (an object literal where an assignment target belongs, a `yield` outside a generator) is refused with code `tree-category` and a message naming the node.

Things the text grammar rejects that a tree cannot carry, because it has no place for them: legacy octal literals and escapes under strict mode, numeric-separator errors, escaped keywords, an unterminated regular expression. A tree never carries them.

The test tooling keeps the older route as a reference: it writes the tree as text, parses the text with the real parser and compares. The unit tests and the test262 runner (`--via-factory --oracle`) assert that the analysis and the reference find the same errors, or accept the tree and give the same scopes, bindings and flags. The reference is not part of the engine.

## Host data

Function, class and class-member nodes can carry an opaque `object? HostData`. `JsRealm.TryGetHostData(value, out data)` returns it for a function or class value. A class constructor reports the class node's data (an explicit `constructor` method's own data is ignored). `TryGetClassMembers` takes the class value, lists the methods, accessors and fields that carry data as `ClassMemberInfo(Name, IsPrivate, IsStatic, Kind, HostData)`, and `Kind` is `Method`, `Getter`, `Setter` or `Field`. Members without data are not listed. Nothing is observable from script, and there is no hook on property writes.

## Async script cells

`EvaluateCell` runs a cell the way a notebook or a REPL does: the text or tree is an async function body (`await` and `return` are allowed at top level), the call returns a promise, and its declarations (`var`, `let`, `const`, functions, classes) go into the global environment and persist for later cells. The completion value of the last expression statement is the promise's value, unless `return` gives another. A redeclaration that conflicts with an earlier cell is thrown synchronously from the call; an error in the body rejects the promise.

## Error positions

`JsRealm.TryGetErrorPosition(error, out frame)` returns the top frame recorded when an error object was created: `Source.Name`, `Position`, `Span` and `Function`, in the coordinates of the original text for built trees. It is `false` for values that are not errors created by the engine.

## Record and replay

A tree run is recorded as `TreeEval`, `TreeAsyncBody`, `Cell` or `TreeCell` (see [record-log.md](record-log.md)). The log keeps a reference to the tree, so an in-process `Replay` of the log re-runs it. A log read back from bytes has no trees; replaying it stops with a divergence that names the "syntax tree". Running trees in a second realm marks the log not replayable.
