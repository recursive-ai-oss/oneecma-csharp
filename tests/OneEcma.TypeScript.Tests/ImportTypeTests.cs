namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary><c>import("m").Name</c> types name what a module exports.</summary>
public class ImportTypeTests
{
    private const string Module = """
        export interface B { v: number }
        export interface G<T> { w: T }
        export class C { m() { return 1; } }
        export enum E { X, Y }
        export const value = 1;
        export const obj = { a: { b: 2 } };
        export namespace N { export interface Inner { z: number } }
        export default interface D { d: number }
        """;

    private static List<string> Check(string source)
    {
        var result = C.Program(new() { ["a.ts"] = source, ["b.ts"] = Module }, "a.ts");
        return result.Diagnostics.Select(d => d.Diagnostic.Code + ":" + d.Diagnostic.Line).ToList();
    }

    [Fact]
    public void They_name_exported_types_and_values() => Assert.Empty(Check("""
        export const n: import("./b").B = { v: 1 };
        export function f(p: import("./b").B, q: import("./b").G<string>, c: import("./b").C, e: import("./b").E.X): number { return p.v + q.w.length + c.m() + e; }
        export const t: typeof import("./b").value = 1;
        export const ns: typeof import("./b") = null!; ns.value.toFixed(); new ns.C().m();
        export const s: typeof import("./b").obj.a.b = 1;
        export const i: import("./b").N.Inner = { z: 1 };
        export const d: import("./b").default = { d: 1 };
        export type R = { next?: import("./a").R };
        export const r: R = { next: {} };
        """));

    [Theory]
    [InlineData("export const n: import('./b').B = { v: 'x' };", "TS2322")]
    [InlineData("export const n: import('./b').Missing = 1;", "TS2694")]
    [InlineData("export const n: import('./b').value = 1;", "TS2694")]
    [InlineData("export const n: typeof import('./b').B = 1;", "TS2694")]
    [InlineData("export const n: import('./b') = 1;", "TS1340")]
    [InlineData("export const n: import('./nope').B = 1;", "TS2307")]
    public void Mistakes_in_them_are_reported(string source, string code) => Assert.Contains(code + ":1", Check(source));

    [Fact]
    public void A_cell_may_use_them()
    {
        var repl = C.Repl(host: new Checking.InMemoryModuleSources(new Dictionary<string, string> { ["b.ts"] = Module }));
        Assert.True(C.Cell("const n: import('./b').B = { v: 1 };", repl).Success);
        Assert.False(C.Cell("const n: import('./b').B = { v: '1' };", repl).Success);
    }
}
