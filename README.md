# OneEcma

[Website](https://recursiveai.org/oneecma/) · [Docs](https://recursiveai.org/oneecma/docs/) · [Cookbook](https://recursiveai.org/oneecma/cookbook/)

**A JavaScript engine for .NET in pure C#, an implementation of ECMA-262 /
ECMAScript®, that tells you why a script failed: where the bad value came
from and how to fix it, in a report short enough for an LLM's context.** Of
test262's reviewed tests outside the unfinished (below stage 4) proposals it
passes all but one; it runs faster than Jint, and keeps `err.message` and `err.stack` exactly as V8
prints them, so code that parses them keeps working.

OneEcma is not affiliated with or endorsed by Ecma International. ECMAScript®
is a registered trademark of Ecma International.

[![NuGet](https://img.shields.io/nuget/v/RecursiveAI.OneEcma)](https://www.nuget.org/packages/RecursiveAI.OneEcma)
[![CI](https://github.com/recursive-ai-oss/oneecma-csharp/actions/workflows/ci.yml/badge.svg)](https://github.com/recursive-ai-oss/oneecma-csharp/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)](#install)
[![License](https://img.shields.io/badge/license-MIT%20OR%20Apache--2.0-blue)](#license)

## A failing script and its report

`checkout.js`:

```js
async function loadOrder(id) {
  return { id, lineItems: [{ price: 4 }, { price: 6 }], total: 10 };
}

async function main() {
  const order = await loadOrder(7);
  const total = order.items.reduce((sum, i) => sum + i.price, 0);
  return total;
}

main();
```

`oneecma run checkout.js` exits with status 1 and prints this on stderr:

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

The headline is V8's wording. The origin of `order`, the suggestion (drawn
only from what the object actually holds) and the stack come from replaying
the run with tracing on, so a run that succeeds pays nothing for them. The
same report is available as [versioned JSON](docs/diagnostic-json.md), and
syntax errors are all reported from one parse.

## Install

```sh
dotnet add package RecursiveAI.OneEcma              # the engine, Intl included
dotnet add package RecursiveAI.OneEcma.Generators   # [JsExport] bindings for .NET types (analyzer only)
dotnet add package RecursiveAI.OneEcma.TypeScript   # run TypeScript; type checking is a preview
dotnet tool install -g RecursiveAI.OneEcma.Cli      # the `oneecma` command: run, check, repl
```

NativeAOT `oneecma` binaries for Windows, Linux and macOS are attached to each
[GitHub release](https://github.com/recursive-ai-oss/oneecma-csharp/releases).

## Use the library

Evaluate a script under limits, and print the report when it throws:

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

Expose .NET types with `[JsExport]` and a source generator writes the
bindings at build time; a wrong argument from script names the .NET member,
the argument path and the types ([guide](docs/guide.md#host-bindings-with-jsexport)).

## Speed

Time against Jint 4.17.0 on a fresh engine per run, parsing included (below 1
is faster). Each bundle's output is checked byte for byte against Node before
it is timed.

| Workload | OneEcma / Jint |
|---|---:|
| lodash: grouping, sorting, cloning, templates over 1000 records | 0.39 |
| React 19 server render of a 300-row table | 0.44 |
| preact: build and serialize a 300-row table | 0.51 |
| Start an engine and run `1 + 1` | 0.74 |

[Every row, memory and the method →](docs/benchmarks.md)

## Why OneEcma

- **Errors that explain themselves.** Where the failing value came from, a
  fix drawn from what the program actually holds, and a `--compact` form for
  readers with little context. Optional auto-repair fixes syntax only when
  there is a single plausible fix ([repair table](docs/repair-table.md)).
- **Complete.** ES2026 plus Temporal and explicit resource management, its
  own RegExp engine with the `v` flag, Intl for every CLDR locale, source
  maps, and TypeScript run with no source map needed. The
  [TypeScript package](docs/typescript-package.md) also checks types, as a
  [preview](docs/typescript-package.md#type-checking-is-a-preview). 51,678
  test262 tests pass and one fails ([conformance](docs/conformance.md)).
- **Safe to run untrusted code.** A script reaches only what the host passes
  in: no file, network, process or environment access. Fuel, memory,
  wall-clock, call-depth and string-length limits end a runaway script with a
  report, and deep nesting cannot overflow the .NET stack
  ([limits](docs/guide.md#limits-and-sandbox)).
- **Reproducible.** Clock, randomness, host-call results and job order enter
  through one host interface and are recorded, so a failed run replays
  exactly ([record log](docs/record-log.md)).
- **Pure C#.** No dependency beyond the .NET base class library; NativeAOT
  and trimming supported.

## Where to go

- **Using it:** the [guide](docs/guide.md) (the library, `[JsExport]`, tools
  from a JSON Schema, the command line, limits, auto-repair, TypeScript), the
  [host API](docs/host-api.md), and the [documentation index](docs/README.md)
  for reports, stack traces, RegExp, Date, Intl and the rest.
- **Evidence:** [test262 conformance](docs/conformance.md),
  [speed against Jint](docs/benchmarks.md),
  [`err.stack` compared with Node](docs/stack-traces.md).
- **A worked host:** [samples/OrderHost](samples/OrderHost).
- **Building from source:** [building](docs/building.md).
- **What changed:** [CHANGELOG.md](CHANGELOG.md).

## License

Licensed under either of [MIT](LICENSE-MIT) or [Apache-2.0](LICENSE-APACHE)
at your option. Third-party data and test suites are listed with their
licences in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Copyright (c) Recursive AI, LLC.
