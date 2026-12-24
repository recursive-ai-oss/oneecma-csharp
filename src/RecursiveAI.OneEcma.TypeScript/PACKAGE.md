# OneEcma TypeScript

**Run TypeScript from .NET, in pure C#, with no Node and no JavaScript build step.** Type checking is included as a preview (see below). The package adds TypeScript to [OneEcma](https://github.com/recursive-ai-oss/oneecma-csharp), a JavaScript (ES2026) engine written in C#. Errors and stack traces point at TypeScript lines and columns. For programs that run TypeScript written by users or by an LLM and need to say why it failed.

```sh
dotnet add package RecursiveAI.OneEcma.TypeScript   # needs .NET 10
```

```csharp
using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.TypeScript;

var runner = new TypeScriptRunner();
TypeScriptResult result = runner.RunScript("""
    const prices: number[] = [2, 3];
    prices.reduce((sum, p) => sum + p, 0)
    """);
Console.WriteLine(result.Value.ToString());                       // 5

try
{
    runner.RunScript("""
        const order = JSON.parse('{ "lineItems": [{ "price": 2 }] }');
        const total = order.items.reduce((sum: number, i: any) => sum + i.price, 0);
        """, "checkout.ts");
}
catch (JsException e)
{
    Console.WriteLine(DiagnosticRenderer.Render(e.Report!));
}
```

The second script type-checks, because `JSON.parse` returns `any`, and fails when it runs:

```
error[TypeError]: Cannot read properties of undefined (reading 'reduce')
 --> checkout.ts:2:21
  |
1 | const order = JSON.parse('{ "lineItems": [{ "price": 2 }] }');
  |               ----------------------------------------------- `order` comes from here: { lineItems }
2 | const total = order.items.reduce((sum: number, i: any) => sum + i.price, 0);
  |                     ^^^^^ `order.items` is undefined
  |
  = help: did you mean `order.lineItems`? (Array, 1 item)
  = note: `order` is typed `any`, so the type checker could not catch this
  = stack: <top-level> (checkout.ts:2)
```

## Type checking is a preview

The package has its own type checker, and it still reports errors in correct code:

- **Everyday programs:** 7 of 100 new programs that `tsc` accepts got a false error. All 100 ran with the same output as in Node.
- **Real packages:** it accepts 70% of 2,798 source files from 13 npm packages, so expect false errors on a project of your own.
- **Where it fails most:** library code with heavy generics, and JSX, which isn't supported.

By default a type error is only a warning and the program still runs, so a false error doesn't stop anything. `TypeCheckMode.Require` in `TypeScriptRunnerOptions.TypeCheck` runs only code that checks, and it also refuses correct code the checker gets wrong. `TypeCheckMode.Skip` turns checking off. `tsc` remains the reference for whether a program is correct.

A script reaches nothing on the machine: no files, network or processes. You give it functions, and declare them for the type checker:

```csharp
var shop = new TypeScriptRunner(new() { Extension = new Shop() });
shop.Engine.DefineGlobalFunction("priceOf", 1, (_, args) => JsValue.FromNumber(2.5));
Console.WriteLine(shop.RunScript("priceOf('apple') * 2").Value.ToString());   // 5

sealed class Shop : TypeScriptExtension
{
    public override string GlobalDeclarations => "declare function priceOf(item: string): number;";
}
```

Limits on steps, memory, time and call depth stop a runaway script; set them through `TypeScriptRunnerOptions.ConfigureEngine`.

## What it does not do

- It is not the TypeScript compiler: it can also accept a program that `tsc` rejects, and word or place an error differently.
- JSX (`.tsx`) does not parse, so it does not run either.
- `console` and timers are not defined; add them like any other host function if scripts need them.
- It does not read `tsconfig.json` or resolve packages from `node_modules`; the host says where imported modules come from.

Documentation: <https://github.com/recursive-ai-oss/oneecma-csharp/blob/main/docs/typescript-package.md>. Source and issues: <https://github.com/recursive-ai-oss/oneecma-csharp>.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
