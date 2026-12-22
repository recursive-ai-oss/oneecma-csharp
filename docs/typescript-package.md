# The TypeScript package

`RecursiveAI.OneEcma.TypeScript` is a TypeScript front-end for the engine. It parses and type-checks TypeScript, keeps the types
for the host to read, and runs the code by building the engine's syntax trees directly from the typed tree. No JavaScript text
is written or parsed on the way, so errors and stack traces report TypeScript lines and columns. It references only the engine,
and works with trimming and NativeAOT.

To only remove type annotations without checking anything, the engine's `ScriptEngine.StripTypes` is enough; see
[typescript.md](typescript.md).

## Check and run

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

LoweredProgram program = TsLowering.LowerCell(cell);
var result = engine.Await(engine.EvaluateCell(program.Program, program.Source));
repl.Commit(cell);                              // later cells now see `items`
```

A universe is not thread-safe; the checking entry points lock it. They parse first, without the lock, so one slow parse
does not hold up other sessions; an extension's `RejectFeature` can therefore be called from several threads at once. `CheckCell` and `ProgramChecker.Check` take a cancellation
token, checked between statements.

### Modules

`ProgramChecker.Check(universe, host, entries)` checks a module graph. `IModuleHost` says where a specifier resolves and what
its source is, so modules can come from a database as easily as from files; `InMemoryModuleHost` serves a dictionary.
`TsLowering.LowerModule` turns each checked module into an ES module tree for the engine's module loader.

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
binding is constant, `TypeUniverse.BuiltInValueNames` lists the library's values, and `TypeStore.InstanceView` gives a host a
distinct type object for one live receiver.

Pass a `CallSiteResolver` to `LowerCell` to learn the type arguments of chosen calls (`ask<Answer>(...)`): lowering wraps the
callee as `__s(site, callee)`, and the host defines `__s`.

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
of nesting is refused with TS9008 once the parser has read it too many times over. Expressions and types nested more than 300
deep end the parse with TS9001.

## Types at run time

The checker's types are not erased. `CheckedModule` gives `ClassOf`, `SignatureOf`, `InterfaceOf`, `ExprTypes`, `ExportedTypes`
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

## Extension points

A host subclasses `TypeScriptExtension` and passes it to `new TypeUniverse(extension)`. Checking and lowering read it from
there; `Parser.Parse` takes it as an optional argument. With none, you get plain TypeScript.

| Member | What it adds |
|---|---|
| `GlobalDeclarations` | Ambient declarations every module and cell sees. |
| `IsBrowserModule`, `BrowserDeclarations` | Which modules see the DOM declarations, and what else they see. By default none do. |
| `LinkMarkers`, `TransientMarkers` | Decorator and JSDoc tag names that become documentation links, or leave a member out of schemas. |
| `RejectFeature` | Refuses a piece of syntax with the host's own diagnostic, whether or not the front-end supports it. |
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

With `TracksActivations`, the host defines `TsLowering.EnterName`, `LeaveName`, `ReturnName`, `ThrowName`, `ReenterName`,
`SuspendName`, `ResumeName` and `IterateName` as realm globals. Public methods with a fixed name pass it to `EnterName`, and
call `ThrowName` when an error escapes them; every return value passes through `ReturnName`, so the host can see which value
wins when a `finally` overrides a `return`. With `HostStoredFields`, it defines `FieldInitName` and calls the method named
`FieldInitMethodName`. Their arguments are documented on those constants.

## Syntax that is not supported

These are reported as errors (TS9001 to TS9007): `namespace` and `module` blocks, `declare global`, `export =`,
`import x = require()`, `export as namespace`, `infer`, key remapping in mapped types, template literal types and `using`
declarations. The type checker is its own implementation of everyday TypeScript, not the TypeScript compiler, and reports
TS9100 where it cannot type something soundly.

## Limits on hostile source

Source nested more deeply than the stack allows ends in a diagnostic (TS9001), or in an exception from the printer
(`InvalidOperationException`), lowering (`LoweringException`) or schema generation (`NotSupportedException`). A type comparison
that takes more than 200,000 steps is reported as TS9002.
