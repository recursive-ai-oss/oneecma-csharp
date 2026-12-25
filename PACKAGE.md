# OneEcma

**A JavaScript engine for .NET in pure C#, an implementation of ECMA-262 / ECMAScript®, that tells you why a script failed: where the bad value came from and how to fix it, in a report short enough for an LLM's context.** Of test262's reviewed tests outside the unfinished (below stage 4) proposals it passes all but one; it runs faster than Jint, and keeps `err.message` and `err.stack` exactly as V8 prints them, so code that parses them keeps working.

OneEcma is not affiliated with or endorsed by Ecma International. ECMAScript® is a registered trademark of Ecma International.

```sh
dotnet add package RecursiveAI.OneEcma              # the engine, Intl included
dotnet add package RecursiveAI.OneEcma.Generators   # [JsExport] bindings for .NET types (analyzer only)
dotnet tool install -g RecursiveAI.OneEcma.Cli      # the `oneecma` command: run, check, repl
```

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

A script that reads `order.items` from an object that holds `lineItems` fails with this report:

```
error[TypeError]: Cannot read properties of undefined (reading 'reduce')
 --> checkout.js:7:23
  |
6 |   const order = await loadOrder(7);
  |                 ------------------ `order` comes from here: { id, lineItems, total }
7 |   const total = order.items.reduce((sum, i) => sum + i.price, 0);
  |                       ^^^^^ `order.items` is undefined
  |
  = help: did you mean `order.lineItems`? (Array, 2 items)
  = stack: main (checkout.js:7)
```

The guide, the speed table against Jint, test262 results, source and issues: <https://github.com/recursive-ai-oss/oneecma-csharp>.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
