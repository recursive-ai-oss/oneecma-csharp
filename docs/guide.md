# Using OneEcma

## The library

Evaluate a script, under limits, and print the report when it throws:

```csharp
using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.Diagnostics;

var engine = new ScriptEngine(new ScriptEngineOptions
{
    Limits = new EngineLimits { Fuel = 50_000_000, WallClockMs = 2_000, MaxCallDepth = 2_000 },
});
try
{
    JsValue result = engine.Evaluate("[1, 2, 3].map(n => n * 2).join('-')", "sum.js");
    Console.WriteLine(engine.ToDisplayString(result));            // 2-4-6
}
catch (JsException e)
{
    Console.WriteLine(DiagnosticRenderer.Render(e.Report!));      // e.Report is the structured report; e.Message is the short form
}
```

Check source without running it (every syntax and early error, not just the first):

```csharp
using RecursiveAI.OneEcma.Syntax;

foreach (Diagnostic d in ScriptEngine.Check("let a = 1;\nlet a = 2;", new ParseOptions { FileName = "two.js" }))
{
    Console.WriteLine(d.Headline);                                // Identifier 'a' has already been declared
}
```

## Host bindings with `[JsExport]`

Mark .NET types and a source generator writes the marshalling at build time (no reflection at run time, so it works under NativeAOT). Only exported members exist in script. A mistake at the boundary names the .NET member, the argument path and the expected and actual types:

```csharp
[JsExport]
public record Item(string Sku, int Quantity, decimal Price);   // copied by value: script passes plain objects

[JsExport]
public class Cart
{
    public decimal Total(Item item) => item.Quantity * item.Price;
}

var host = new ScriptEngine(new ScriptEngineOptions
{
    Configure = e =>                                           // also runs in the replay that explains a failure
    {
        JsExports.InstallAll(e.MainRealm);                     // generated
        e.MainRealm.DefineData(e.Global, "cart", e.MainRealm.Wrap(new Cart()));
    },
});

host.Evaluate("cart.total({ sku: 'pen', quantity: 3, price: 1.5 })", "a.js");     // 4.5
host.Evaluate("cart.total({ sku: 'pen', quantity: '3', price: 1.5 })", "bad.js");
```

The second call throws a `JsException` whose report is:

```
error[TypeError]: Cart.Total: argument 'item.quantity' must be an integer (System.Int32), got string "3"
 --> bad.js:1:1
  |
1 | cart.total({ sku: 'pen', quantity: '3', price: 1.5 })
  | ^^^^^^^^^^ `item.quantity` is string "3", expected an integer (System.Int32)
  |
  = help: convert the string first: Number("3")
  = note: host function: Cart.Total(Item item)
  = stack: Cart.Total [.NET] ← <top-level> (bad.js:1)
```

Exceptions cross in both directions: a .NET exception inside a host call reaches script as an `Error` that carries the .NET type (except `OutOfMemoryException`, which ends the run with a memory-limit report script cannot catch), and a script throw reaching C# is a `JsException` with the full report; reports interleave script and .NET frames. [samples/OrderHost](../samples/OrderHost) is a larger worked example, and [docs/js-export.md](js-export.md) lists what can be exported and the generator's diagnostics.

## Tools from a JSON Schema

`JsonSchemaTools` registers a host function whose argument is checked against a JSON Schema before your handler runs, with the same error form. This is how an agent host exposes its tools to scripts:

```csharp
JsObject fn = JsonSchemaTools.Define(realm, "createOrder",
    """{ "type": "object", "required": ["id"], "properties": { "id": { "type": "integer" } } }""",
    args => args);
realm.DefineData(realm.Global, "createOrder", JsValue.FromObject(fn), JsAttributes.Method);
// createOrder({ id: 'x' })  ->  TypeError: createOrder: argument 'args.id' must be an integer, got string "x"
```

## Syntax errors

Syntax and early errors are reported all at once, not just the first:

```
$ oneecma check two.js
error[SyntaxError]: Identifier 'a' has already been declared
 --> two.js:2:5
  |
1 | let a = 1;
  |     ----- first declared here
2 | let a = 2;
  |     ^^^^^ declared again here
  |
  = help: rename one of them, or assign with `a = 2` if `a` should change
  = note: not repaired automatically: every fix changes what the program means
  = note: a second error follows: both are reported from one parse

error[SyntaxError]: Unexpected token ';'
 --> two.js:3:9
  |
3 | let b = ;
  |         ^ expected an expression before `;`
  |
  = help: give `b` a value, or remove the declaration

error: aborting due to 2 syntax errors
```

The same reports are available as versioned JSON ([diagnostic-json.md](diagnostic-json.md)).

## The command line

```
oneecma run [--module] [--check] [--locals] [--compact] [--mode fast|friendly] <file>
                                         run a script; report on stderr and exit status 1 on an uncaught error;
                                         --locals adds the bindings of each frame (`= locals in f: a = 1, ...`);
                                         --compact prints the short report
oneecma check [--module] [--compact] [--format text|json] [--source-map <map>] [--repair [--out <path>]] <file>
oneecma repl [--ts] [--mode fast|friendly]
                                         multi-line input, top-level await, .exit; --ts (preview) takes TypeScript
```

`check` parses and runs the early errors only.

### TypeScript files

`.ts` and `.mts` files are TypeScript. `run` erases their types ([typescript.md](typescript.md)) and runs them as modules. **Nothing is type checked and no type error is ever printed.** They can import each other and `.js` files (`./x`, `./x.ts`, `./x.js` meaning `x.ts`, or a directory's `index.ts`), and `.js` files run with `--module` can import `.ts` files. Reports show the lines of the file as you wrote it.

Erasing keeps every import that does not say `type`, so import a type with `import type { User } from './types'` (or `import { type User, load } ...`); a plain import of a type fails to link. Syntax that needs generated code (`enum`, namespaces that contain values, constructor parameter properties, `export =`, `import x = require()`, `<T>x` casts, parameter decorators) is refused with a report before the file runs.

`check` erases the types of the one file it is given and reports what cannot be erased or does not parse. It reads no imports and reports no type errors. `--source-map` and `--repair` are for JavaScript only.

**Type checking (preview).** `run --check` type checks the program and everything it imports with the TypeScript package ([typescript-package.md](typescript-package.md)), reports type errors as warnings and runs it anyway. It also runs `enum`, namespaces and parameter properties. It is a preview: the checker still reports errors in code that is correct, and misses some real ones. On a JavaScript file it needs `--module` (it then checks the `.ts` files the program imports); without it there is nothing to check, and the command says so and exits with status 2. `repl --ts` (also a preview) takes TypeScript and checks each entry.

`.tsx` is not supported. Colour is used only on a terminal and never when `NO_COLOR` is set; `--format json` writes the JSON report to stdout.

`--compact` (also `RenderOptions.Compact`) is for readers with limited context, such as language models: headline, `-->` location, the source line with its underline and label, the origin label when the value's source is known, the single most useful `help:`, and a one-line stack only when there is more than one frame. Blank gutter lines, `...` separators, extra helps and notes, locals and source-line context are dropped, and long lines are cut to about 100 columns.

## Two API layers

- **Low level:** `JsValue` (a 16-byte struct, no boxing of numbers), `JsObject`, `JsRealm`, property and function callbacks, promises, modules, `IJsHost` for everything environmental (clock, randomness, locale, modules, output) and the job queue. Everything else is built from these public pieces. See [docs/host-api.md](host-api.md).
- **Happy path:** `ScriptEngine.Evaluate` and `ScriptEngine.Check`, `[JsExport]`, `JsonSchemaTools`, and the `oneecma` command.

## Limits and sandbox

A script reaches only what the host passes in: the engine has no file, network, process or environment access of its own. Every source of nondeterminism (clock, randomness, host-call results, job order) enters through `IJsHost` and is recorded, so a failed run is replayed exactly to build its report.

`EngineLimits` bounds fuel (steps charged at calls, loop back-edges, RegExp backtracking and long-running built-ins), allocated memory, wall-clock time, call depth and string length. Fuel, memory, wall clock and native re-entry depth end the run with a `JsLimitException` carrying a report like any other error; call depth and string length throw a `RangeError` the script can catch. Cancellation is a `CancellationToken` on every computing entry point; a cancelled call throws `OperationCanceledException` and carries no report. Parsing and the executor use explicit stacks or depth counters, so deep nesting in a script cannot overflow the .NET stack. Defaults are in the XML docs of `EngineLimits` and in [docs/runtime.md](runtime.md).

## Auto-repair

Off by default and syntax-only. `ScriptEngine.CheckAndRepair` (or `oneecma check --repair`) acts only on source that fails to parse, applies a fix only when it is the single plausible one and the result parses, and turns every fix that could change meaning into a suggestion. Applied repairs are listed first in the report and the repaired source is returned:

```
$ oneecma check --repair extra.js
repair[R001]: removed an extra closing delimiter
 --> extra.js:2:38
  |
2 | const doubled = items.map(x => x * 2));
  |                                      ^ removed
  |
  = note: the repaired source parses and is returned with this report
const items = [1, 2, 3];
const doubled = items.map(x => x * 2);
print(doubled);
```

Each rule, with examples, is in [docs/repair-table.md](repair-table.md).

## TypeScript

The `RecursiveAI.OneEcma.TypeScript` package type-checks and runs TypeScript, enums and parameter properties included:

```csharp
using RecursiveAI.OneEcma.TypeScript;

var runner = new TypeScriptRunner();
TypeScriptResult result = runner.RunScript("const n: number = 21\nn * 2");
```

See [typescript-package.md](typescript-package.md). Without that package, `ScriptEngine.StripTypes` runs `.ts` files that use only erasable syntax. It blanks annotations, generics, `as`/`satisfies`/`!`, `interface`/`type`/`declare` declarations, overload signatures, `implements`, access modifiers and `import type`/inline `type` specifiers, and keeps every other character where it was, so reports and `err.stack` point at the original line and column with no source map:

```csharp
using RecursiveAI.OneEcma.Syntax;   // TypeStripOptions, TypeStripResult

TypeStripResult r = ScriptEngine.StripTypes(File.ReadAllText("orders.ts"), new TypeStripOptions { FileName = "orders.ts" });
// r.Code is JavaScript (null on failure); r.Diagnostics explains what was refused
```

Constructs that need generated code (`enum`, namespaces with values, constructor parameter properties, `import x = require()`, `export =`, `<T>x` casts, parameter decorators) are refused with a report that suggests the plain-JavaScript form. Nothing is type-checked. Details: [docs/typescript.md](typescript.md).
