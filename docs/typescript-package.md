# The TypeScript package

Install it with `dotnet add package RecursiveAI.OneEcma.TypeScript`. The `oneecma` command includes it for `run --check` and `repl --ts`.

`RecursiveAI.OneEcma.TypeScript` is a TypeScript front-end for the engine. It parses and type-checks TypeScript, keeps the types
for the host to read, and runs the code by building the engine's syntax trees directly from the typed tree. No JavaScript text
is written or parsed on the way, so errors and stack traces report TypeScript lines and columns. It references only the engine,
and works with trimming and NativeAOT.

Running TypeScript is a finished feature; [type checking is a preview](#type-checking-is-a-preview).

To only remove type annotations without checking anything, the engine's `ScriptEngine.StripTypes` is enough; see
[typescript.md](typescript.md).

## Run it

`TypeScriptRunner` owns an engine and runs scripts, async bodies and module graphs on it.

```csharp
using RecursiveAI.OneEcma.TypeScript;
using RecursiveAI.OneEcma.TypeScript.Checking;

var files = new Dictionary<string, string>
{
    ["main.ts"] = "import { area } from './shapes'; export const out: number = area(2);",
    ["shapes.ts"] = "export const area = (r: number): number => 3 * r * r;",
};
var runner = new TypeScriptRunner(new TypeScriptRunnerOptions { Modules = new InMemoryModuleSources(files) });

TypeScriptResult module = runner.RunModule("main.ts");             // Value is the module namespace
TypeScriptResult script = runner.RunScript("let total: number = 2\ntotal * 21"); // later scripts see `total`
TypeScriptResult body = runner.RunAsyncBody("return await Promise.resolve(1);");
TypeScriptResult checkedOnly = runner.Check("main.ts");             // nothing runs
```

| Option | Meaning |
|---|---|
| `TypeCheck` | `Report` (default): type errors are warnings and the program runs. `Require`: any type error stops the run before anything executes, so only checked code runs. `Skip`: no checking, faster to start. |
| `EnforceAccess` | `private`, `protected` and `readonly` also hold at run time for untyped values. Off by default, as in TypeScript; `LoweringOptions.EnforceAccess` is the same switch for hand lowering. |
| `Modules` | An `IModuleSources`. TypeScript and `.js` modules import each other; a `.js` module is not type-checked and its exports are `any`. |
| `Universe`, `Extension` | Share a type universe, or extend TypeScript (below). |
| `ConfigureEngine` | Limits, execution mode, globals and the host (derive it from `TypeScriptModuleHost` when `Modules` is set). |
| `OnDiagnostics` | Receives the warnings before the code runs. They are also in `TypeScriptResult.Diagnostics`. |

Source that does not parse, or uses syntax that is not supported (below), never runs, in any mode: the run throws
`TypeScriptException` with the reports. A script that throws gives the engine's usual `JsException`, whose report points into the
`.ts` source and adds what the checker knows: a type error on the failing line, or the declared type of the value that turned out
to be `undefined`. Type errors use the same report style, with the TypeScript code as their kind (`warning[TS2322]`).

Top-level declarations of a script stay visible to later scripts of the same runner. Declare host functions for the checker with
`TypeScriptExtension.GlobalDeclarations`, and define them on `runner.Engine`.

`TypeScriptPaths` says which files an import path can mean; a custom `IModuleSources` can use it to resolve the same way. The rest of
this page is the public low-level API the runner is built from.

## Check and run by hand

```csharp
using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;

var universe = new TypeUniverse();              // built-in library and type store; reuse it
var repl = new ReplEnvironment(universe);       // bindings that later cells can see

var engine = new ScriptEngine();
LoweringRuntime.Install(engine.MainRealm);      // once per realm that runs lowered code

CellResult cell = repl.CheckCell("""
    interface Item { name: string; price: number }
    const items: Item[] = [{ name: "pen", price: 2 }];
    items.reduce((sum, i) => sum + i.price, 0)
    """);

if (!cell.Success)
{
    foreach (var d in cell.Diagnostics) Console.Error.WriteLine(d);   // nothing runs
    return;
}

LoweredProgram program = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
var result = engine.Await(engine.EvaluateCell(program.Program, program.Source));
repl.Commit(cell);                              // later cells now see `items`
```

`CheckCell` and `ProgramChecker.Check` take a cancellation token, checked throughout checking, so a cancelled check ends within a fraction of a second. Work that completes declarations of earlier cells, modules kept from them or the built-in library finishes first, so that it is not left half done. A finished result does not depend on the token.

A universe can live as long as a server does. It holds the built-in library and, weakly, the types made of checked code:
once a host drops the results, sessions and runners that refer to an old version of its modules, the collector frees that
version, with no call to make. A type something still refers to stays the one type for its shape. Types made of nothing but
the library and literals of up to 64 characters are kept for good.

`LowerCell` and `LowerModule` take `LoweringOptions`. There is no default: `EnforceAccess` is `required`, so that a host says
whether lowered code checks access at run time.

| Option | Meaning |
|---|---|
| `Modules` | Where the import specifiers resolve. Without it they are kept as written. |
| `CallSites` | A `CallSiteResolver`, asked about the calls of a cell (below). |
| `EnforceAccess` | Required. Run-time guards for `private`, `protected` and `readonly`, which TypeScript does not have. Set it to `true` when code you do not trust must not reach members it was not given. (`TypeScriptRunner` has its own switch, off by default.) |
| `AllowTypeErrors` | Lower code that has type errors. Off by default. |

Lowering checked code can still throw a `LoweringException`, with a `Code` and a `Span` in the .ts source: `OETS0008` when the
source nests further than lowering follows, `OETS0007` for a construct lowering has no mapping for, which is a defect in the
package.

### Threads

Types may be read from any thread, also while other threads check, lower or declare in the same universe: `TypeSymbol`,
`MemberSymbol` and `SignatureSymbol`, `TypePrinter`, `Describe`, JSON Schema, `CheckedModule`, `CellResult` and a REPL's
bindings. No scope is needed.

Members, signatures and base types are built when first asked for. That first read takes the universe's lock, so it waits
while another thread holds it (a long check, for example), and it runs on the reading thread, callbacks included. A read of
what is already built takes no lock. Lookups by name (`GlobalType`, `FindProperty`, the members of `CheckedModule` that
find a symbol, a REPL's bindings) take the lock each time.

Checks, lowerings and declarations in one universe take turns. Calls on one `ReplEnvironment` or one `TypeScriptRunner` must
not overlap; reading a REPL's `Bindings`, `TypeBindings` and `IsConstant` from another thread is allowed.

`EnterScope` is for a consistent view over several reads: while you hold it, no other thread checks or declares.

```csharp
using (universe.EnterScope())
{
    foreach (var (name, type) in repl.Bindings) Console.WriteLine($"{name}: {type}");
}
```

The scope is reentrant and belongs to the thread, so it cannot be held across an `await`. Do not hold it around a check or a
lowering, which would then stay on your thread, with only that thread's stack for deeply nested source.

Callbacks (extension, module sources, symbol provider, call site resolver) may enter the scope and read types. Each arrives
either on the thread that made the call or on a helper thread that already holds the scope (see the limits below), never on
one that would have to wait for the caller. Two things can still deadlock, and a host must avoid both:

- a callback that waits for another thread which reads or checks in the same universe;
- a lock of your own that a callback takes, held elsewhere around a call into the package or around a first read of a type.
  Locks do not follow to the helper thread either.

| Callback | Thread |
|---|---|
| `RejectFeature`, `LinkMarkers`, `TransientMarkers` while parsing | The thread that called for the parse, however deeply the source nests. A module first parsed while the checker is running is asked about on the checker's thread. |
| Module sources before the check starts | The calling thread. |
| Everything during checking and lowering | The calling thread, or the helper thread, which holds the scope. |

A first read of a type brings its callbacks to the reading thread. Parsing happens outside the lock, so that one slow parse
does not hold up other sessions; `RejectFeature` can therefore be called from several threads at once.

### Modules

`ProgramChecker.Check(universe, sources, entries)` checks a module graph. `IModuleSources` says where a specifier resolves and what
its source is, so modules can come from a database as easily as from files; `InMemoryModuleSources` serves a dictionary.
`TsLowering.LowerModule` turns each checked module into an ES module tree for the engine's module loader.

A REPL's cells can import what a program check already checked, so that both see the same classes and enums:
`repl.UseCheckedModules(result)` replaces what the environment holds with the result's modules, and
`repl.AddCheckedModules(result)` adds to it. A module already held is kept, and a module of the new result that has syntax
errors, or that imports (directly or not) a module held as another copy, left out, or missing from the result, is left out too:
the next cell that needs it checks it again against what is held. Both refuse a result from another `TypeUniverse` with
`ArgumentException`. Check results with the same `ISymbolProvider` as the environment uses. Held modules are all dropped when
the module host's source for one of them changes.

### Host functions and values

Declare what the realm provides so that checked code can use it:

```csharp
repl.DeclareHost("declare function fetchOrder(id: string): Promise<{ total: number }>;");
repl.DefineData("request", new Dictionary<string, object?> { ["id"] = "A-7" });   // typed from its shape
```

An `ISymbolProvider` answers for types only the host knows while checking, such as the concrete class of a stored object. A
member only the provider knows can be read but not assigned (TS2540), and one that refines a declared member keeps the
declared access rules. A literal key (`x["name"]`) follows the same rules as `x.name` when the provider answers for the name, or
for receivers where `TreatsKeysAsMembers` is true.

A cell may name, in annotations, any class, interface or enum outside the library that its bindings reach, so `let r: Result =
job.run()` checks when only `job` was declared. A name two reachable types share is left out. `IsConstant` says whether a
binding is constant, `TypeUniverse.BuiltInValueNames` lists the library's values, and `TypeUniverse.InstanceView` gives a host a
distinct type object for one live receiver. `TypeUniverse.FindProperty` looks a property up on a type, and `TypeUniverse.Any`,
`String`, `Number`, `Boolean` and the other primitives, with `GlobalType` for the library's interfaces, supply types for
`DefineGlobal` and a symbol provider. `universe.Number` is the type `number`; `GlobalType("Number")` is the interface `Number`.

Set `LoweringOptions.CallSites` to learn the type arguments of chosen calls (`ask<Answer>(...)`): the resolver reads them with
`module.TypeOf`, lowering wraps the callee as `__tsSite(site, callee)`, and the host defines `__tsSite`.

### Reserved names

`LoweringHooks` names every global a lowered tree can call and documents its signature. Those names, and every other name
lowering makes up (locals, private fields, parameters), start with `__ts`. A host that must keep source away from the hooks
refuses source that writes such a name, asking `LoweringHooks.IsReserved(name)`.

## Source that is still being written

A host that reads TypeScript as it is produced often has to know whether something in it is code or literal text: a
closing marker it is waiting for does not count inside a string. `TextRegionScanner` answers that without parsing:

```csharp
using RecursiveAI.OneEcma.TypeScript.Syntax;

var scanner = new TextRegionScanner();
scanner.Append("print(\"</end>");                   // chunks of any size, as they arrive
TextRegion region = scanner.RegionAt(7);              // String: the marker is inside a literal
```

The regions are code, comment, string, template text and regular expression; the expression inside `${ }` is code.
Unclosed literals, comments and braces are normal, and each character is read once. `RegionAt(scanner.Length)` says
what is still open. A region does not change as more text arrives, except that a `/` which is so far the last character
reads as code until the next one shows what it starts. `TextRegionScanner.RegionAt(source, position)` is the form for a
single question; it reads the source from the start, so keep a scanner when asking repeatedly.

Regular expressions are told from division by the tokens before the `/`, which agrees with the parser on ordinary code.
The known exception is a statement that begins with a regular expression on the line after a type, with no `;`
between them (`let x: number` then `/re/.test(s)`): it is read as division.

`Parser.Parse` is also safe on unfinished source: it returns diagnostics. Text that can be read two ways at many levels
of nesting is refused with OETS0002 once the parser has read it too many times over. Statements, expressions, types and
binding patterns may nest as deeply as the engine allows source to (`ParseOptions.MaxDepth`, 4096 by default, counted
together); a source that nests further gets one OETS0001 at the token where it went too far, and nothing after it is read.
The engine counts some constructs as two or more levels, so it stops at about half as many brackets or fewer; the package
is never stricter about JavaScript than the engine's parser.

## Types at run time

The checker's types are not erased. `CheckedModule` gives `ClassOf`, `SignatureOf`, `InterfaceOf`, `TypeOf`, `ExportedTypes`
and `ExportedValues`; `CellResult.Declarations` lists what a cell declared. A `TypeSymbol` has its kind, members (with access,
`readonly`, optionality and documentation), signatures and index signatures.

Lowered trees carry these as host data: a function's `SignatureSymbol`, a class's `TypeSymbol` and a field's `MemberSymbol`,
readable from runtime values with `JsRealm.TryGetHostData` and `JsRealm.TryGetClassMembers`. `DocInfo` holds the JSDoc summary
and tags.

`private`, `protected` and `readonly` also hold at run time for values the checker could not type: the functions installed by
`LoweringRuntime.Install` throw a `TypeError`. A host object that implements `IFixedShape` refuses `delete` and new properties.

## JSON Schema

`JsonSchema.From(type)` returns a draft 2020-12 subset. `JsonSchema.FromStrict(type)` returns the form that structured-output
providers accept: every property required, optional ones nullable, objects closed.

## Browser bundles

`BrowserJsPrinter.Print(file)` prints a parsed file as type-stripped JavaScript to serve to a browser. It is the only part of
the package that produces JavaScript text.

## The built-in library

Every module sees declarations for what the engine provides: ECMAScript 2026 with the next-edition features the engine ships,
`Intl`, `Temporal`, typed arrays, `Atomics`, `Reflect`, `Proxy`, and the utility and decorator types of the TypeScript handbook
(`Partial`, `Awaited`, `Uppercase`, `ThisParameterType`, `ClassMethodDecoratorContext` and the others). A test compares the
declarations with the engine's globals and prototypes in both directions. `Intl`, `Temporal`, the buffers and each typed array
are parsed when a program first names them.

The declarations were written from the specifications, so they are not identical to TypeScript's own: some option strings are
plain `string`, `globalThis` is `any`, and there is one library whatever the target.

### What the host provides

The engine has no `console`, timers or web APIs. A host that installs them says so with `TypeScriptExtension.HostApis`;
by default none is declared, so that `console.log` in a realm without a console is reported while checking and not only when it
throws. `DefineGlobal` in the realm installs a value; it declares nothing to the checker.

| `HostApiSet` | Declares |
|---|---|
| `Console` | `console`, with all its usual methods |
| `Timers` | `setTimeout`, `setInterval`, `clearTimeout`, `clearInterval`, `queueMicrotask` |
| `StructuredClone` | `structuredClone` |
| `Web` | events, `AbortController`, `URL`, `URLSearchParams`, `TextEncoder`/`TextDecoder`, `atob`/`btoa`, `Blob`, `File`, `FormData`, streams, `fetch`, `Request`, `Response`, `Headers`, `crypto`, `performance`, `MessageChannel`, `WebSocket` |

A host whose console has only some of the methods declares those in `GlobalDeclarations` and leaves `Console` out, as the
`oneecma` commands do.

A browser module (`IsBrowserModule`) sees every set and a hand-written part of the DOM. Anything else a realm has goes in
`GlobalDeclarations`, which may also add members to built-in interfaces:

```csharp
sealed class Server : TypeScriptExtension
{
    public override HostApiSet HostApis => HostApiSet.Console | HostApiSet.Web;
    public override string GlobalDeclarations => "declare function readConfig(name: string): string;";
}
```

## Extension points

A host subclasses `TypeScriptExtension` and passes it to `new TypeUniverse(extension)`. Checking and lowering read it from
there; `Parser.Parse` takes it as an optional argument. With none, you get plain TypeScript.

| Member | What it adds |
|---|---|
| `HostApis` | Which sets of host APIs every module and cell sees. |
| `GlobalDeclarations` | Ambient declarations every module and cell sees. |
| `IsBrowserModule`, `BrowserDeclarations` | Which modules see the DOM declarations, and what else they see. By default none do. |
| `LinkMarkers`, `TransientMarkers` | Decorator and JSDoc tag names that become documentation links (`DocInfo.Links`), or leave a member out of schemas (`DocInfo.IsTransient`). |
| `RejectFeature` | Refuses a piece of syntax with the host's own diagnostic, whether or not the front-end supports it. Source with a rejected construct does not run, whatever code the diagnostic has (imported declaration files never run, so there it stops a run only when type errors do). |
| `CheckClass` | Extra rules per class. |
| `HasOwnedFields`, `OwnedFieldWrite` | Classes whose properties only their own code writes; arrays read from outside are read-only. |
| `Instrument` | Activation tracking for methods, and fields stored by the host. |

```csharp
sealed class AuditedModels : TypeScriptExtension
{
    public override string GlobalDeclarations => "declare class Model { readonly id: string; }";

    public override ExtensionDiagnostic? RejectFeature(LanguageFeature feature, string construct, SourceSpan span) =>
        feature == LanguageFeature.Enum ? new("APP001", "Use a union of string literals instead of an enum.") : null;

    public override bool HasOwnedFields(TypeSymbol cls) => cls.Extends("Model");

    public override ClassInstrumentation? Instrument(TypeSymbol cls) =>
        cls.Extends("Model") ? new ClassInstrumentation { TracksActivations = true } : null;
}
```

With `TracksActivations`, the host defines `LoweringHooks.EnterName`, `LeaveName`, `ReturnName`, `ThrowName`, `ReenterName`,
`SuspendName`, `ResumeName` and `IterateName` as realm globals. Public methods with a fixed name pass it to `EnterName`, and
call `ThrowName` when an error escapes them; every return value passes through `ReturnName`, so the host can see which value
wins when a `finally` overrides a `return`. With `HostStoredFields`, it defines `FieldInitName` and calls the method named
`FieldInitMethodName`. Their arguments are documented on those constants.

## Diagnostic codes

A diagnostic that TypeScript also has carries TypeScript's `TS` code. The front-end's own have the prefix `OETS`, one meaning
each, and the constants in `TypeScriptDiagnosticCodes`. A code is never reused for something else. Give a host's own
diagnostics a different prefix.

| Code | Constant | Meaning |
|---|---|---|
| `OETS0001` | `TooDeeplyNested` | Source nests further than the parser follows. |
| `OETS0002` | `TooAmbiguousToParse` | Source could be read so many ways that parsing was given up. |
| `OETS0003` | `TooDeepToCheck` | A statement nests too deeply, or a declaration refers to itself in a way the checker cannot follow. |
| `OETS0004` | `TypesTooComplex` | Comparing two types took more steps than allowed. |
| `OETS0005` | `InternalCheckerError` | A defect in the type checker. |
| `OETS0006` | `NotSupported` | A construct the type checker cannot type. |
| `OETS0007` | `CannotLower` | A construct lowering has no mapping for (`LoweringException`). |
| `OETS0008` | `TooDeepToLower` | Source nests further than lowering follows (`LoweringException`). |

## What may change between versions

- The `RecursiveAI.OneEcma.TypeScript.Syntax` tree (nodes, `Parser`, `SyntaxWalk`, `SourceFile`) grows with the language
  and may change in a minor version. It is marked `[Experimental]`: a project that uses it suppresses `OETS_SYNTAX`.
  `SourceSpan`, `TypeScriptDiagnostic` and `TextRegionScanner` are not part of that.
- The text of messages and of printed types (`TypePrinter`, `Describe`, `Signature()`, `ToString()`) may change. Match on codes.
- The checker may report errors in a minor version that it missed before. A host that runs only checked code (`Require`)
  should pin the version it has tested.

## Inference and narrowing

As in the compiler with `strict` on:

- `let x;`, `let x = null` and `const a = []` take their type from what is assigned or pushed, point by point through the code.
- Callbacks, object members and setters take parameter types from where they are written: the expected type, a getter, a tag
  function or a rest parameter.
- Conditions narrow through `const` aliases, destructured discriminants, optional chains, `switch (true)`, assertion functions,
  `in` and exhaustive switches.
- A function that only tests a parameter is a type guard without saying so: `xs.filter(x => x !== null)` drops `null`.
- What was narrowed stays narrowed inside an arrow function or function expression when nothing assigns the variable afterwards.
- A literal is kept where the expected type asks for one: in tuples, template literal types, collections and generic calls.
- Arithmetic and comparison accept branded numbers and type parameters constrained to numbers or strings.
- Computed property names that are literals, `const` values of a literal type or symbols name members; other computed names in
  object literals become an index signature.
- `super` in static members and static blocks, `globalThis`, and self references that do not feed their own type are typed.
- `// @ts-ignore`, `// @ts-expect-error` and `// @ts-nocheck` silence type errors. An `@ts-expect-error` that silences nothing is
  not reported, since this checker does not find every error the compiler does.

Where the checker cannot follow a variable's assignments (some loop and callback positions) it types a read as `any`.

## Namespaces, import and export assignments, `using`

- `namespace` and `module` blocks merge with each other and with a class, function or enum of the same name, and run as the
  objects TypeScript documents. A namespace holding only types leaves nothing behind.
- An `enum` written in several parts is one enum, and an `interface` with the name of a class adds its members to the class.
- `declare module "name"` (with `*` patterns, or without a body for "anything") and `declare global` add declarations for the
  whole check, from any file that is part of it. `declare global` can add new names; adding members to a built-in interface
  is not supported.
- There is no CommonJS: `export = x` is the module's default export, and a module that uses it imports as `x` through
  `import x = require("m")`, `import x from "m"` and `import * as x from "m"`, with named imports reading its properties.
  `import x = require("m")` of an ordinary module is its namespace object. `export as namespace N` declares `N` for the
  checker only; the host provides the value.
- The printer cannot see another module, so it writes `import x = require("m")` as the default export, or the namespace when
  there is none.
- `using` and `await using` are the engine's own. A cell cannot declare one at its top level, which outlives the cell; a
  block or a function can.

## Grammar errors

Source that parses but that TypeScript rejects for its form is refused with TypeScript's code and message: misplaced
modifiers and decorators, implementations and statements in ambient declarations, names reserved in strict code, jumps with
no target, malformed parameter lists and accessors, duplicate object literal properties and legacy octal literals. Using an
`import type` name as a value is TS1361. The list is not complete.

## Type-level programming

Conditional types with `infer`, template literal types with the `Uppercase`, `Lowercase`, `Capitalize` and `Uncapitalize`
helpers, mapped types with `as` key remapping, variadic tuples, rest parameters typed by a type parameter, recursive type
aliases and mixin classes are evaluated. A host can still refuse `infer`, template literal types or key remapping through
`RejectFeature`.

Known gaps: assignability is less precise than the TypeScript compiler's for some generic `keyof`, indexed access and
conditional types.

## Type checking is a preview

The type checker is its own implementation of everyday TypeScript, not the TypeScript compiler, and it still reports errors in
correct code. `tsc` remains the reference for whether a program is correct.

- **By default a type error is only reported and the program still runs** (`TypeCheckMode.Report`), so a false error is a warning too
  many. With `Require`, correct code that the checker gets wrong does not run.
- **Everyday programs:** of 100 new programs of 34 to 60 lines, written after the last fixes to the checker and accepted by `tsc`
  6.0.3 in strict mode, 7 got a false error. All 100 ran and printed the same as Node running `tsc`'s output. Those seven causes
  are fixed. Of 50 further programs, 3 still got a false error: an array literal that spreads a union of tuples,
  `Promise.resolve` of a generic value that may be `undefined`, and string literals passed for a `readonly K[]` parameter.
- **Real packages:** of 2,798 source files from 13 npm packages, 1,965 (70%) are accepted. 222 do not parse, and 611 get at least one
  false error; some of those only because a package they import was not installed for the measurement.
- **It fails most** on library code with heavy generics (conditional, mapped and `keyof` types, inference through several generic
  calls) and on JSX, which does not parse and so does not run.
- It can also miss an error that `tsc` reports. Where it knows that it cannot type something soundly, it reports OETS0006.

## Limits on hostile source

Deeply nested source does not depend on the host's thread. When source nests more than a few dozen levels, or the caller
has little stack left, parsing, checking, lowering and printing run on a helper thread with a large stack while the caller
waits. Extension, module host and symbol provider callbacks made during that work arrive on the helper thread:
`AsyncLocal` values follow, thread-static ones and locks the caller holds do not. A caller that already holds
the universe's scope (`EnterScope`) stays on its own thread. Once a universe has seen deeply nested source, its later checks run on a
helper thread too.

Chains such as `a + b + c` or `a.b.c` are not nesting and have no limit of their own. One too long to walk ends in a
diagnostic (OETS0003), or in an exception from the printer (`InvalidOperationException`), lowering (`LoweringException`) or
schema generation (`NotSupportedException`). A reference more than 128 links long is not narrowed. A type comparison
that takes more than 200,000 steps is reported as OETS0004. Instantiation that nests 500 deep (100 for one recursive alias),
multiplies past 500,000 instantiations at once or creates more than 800,000 types in one check is reported as TS2589; a
template literal type that would expand to 100,000 strings or more is TS2590, and a tuple of more than 1,000 elements TS2799.

### The size of a check

Little source can ask for a great many types, long texts, members of wide objects or error messages. Besides the counts above,
a check therefore adds up what it makes, at a rough size in bytes: 500 for a type (and 500 more for an instantiated object
type), 250 for a property, 200 for a signature and 80 for each of its parameters, 30 for each entry of a union, intersection,
tuple or member table, and 4 for each character of a literal text or an error message. Past the limit it stops with TS2589,
reported once, which no comment directive removes.
The limit is `TypeUniverse.CheckSizeLimit`, 1,000,000,000 unless the application sets it, plus 1,500 for each character of the
source the check reads (the built-in library not included), up to `TypeUniverse.CheckSizeCeiling`, 2,000,000,000.

A check that stops has not looked at what it did not get to. Those modules are not `Success`, `TsLowering` never lowers them,
and a `TypeScriptRunner` does not run anything of that check: it throws `TypeScriptException`, whatever `TypeCheck` says. Their
syntax errors are still reported; type errors in them are not.

The check of one module can also end early for another reason: another limit, source nested too deeply, or a fault of the
checker. That is reported as before, and type errors still need not stop a run. But access rules (`EnforceAccess`) and what a
`TypeScriptExtension` adds rest on the types, so a module whose check ended early is not lowered when either is in use.

The sum is counted, not measured, so it does not depend on the machine. A new universe given the same source answers the same.
A universe that has checked before charges a check for the types it finds again, but not for the work that led to them and is
now remembered, so near the limit its answer can differ from a new universe's. How much it still remembers can depend on the
garbage collector.

After 20,000,000 characters of error messages in one check, each further message is cut to 1,000 characters; a single message
is never longer than 100,000, and a literal text written in a type is cut at 10,000. All are marked with `...`.

Expect up to about 3 GB of process memory for one check of source written to use it up, and more in a universe that is kept:
the limit is not a bound on the memory of the process. Short-lived objects, what a `TypeUniverse` keeps from earlier checks, and
the source itself come on top, and checking can take long well below the limit. For source you did not write, set a deadline,
and use a process with a memory limit of its own if it must not exceed a figure.

A conditional or mapped type that still depends on a type parameter builds its branches or value type only when something reads
them, so a recursive generic alias that is never given a concrete type costs work in proportion to its source. A type that is
infinite is reported once and its expansion is abandoned there.
