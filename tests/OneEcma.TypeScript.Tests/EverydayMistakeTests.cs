using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>The other side of <see cref="EverydayCorpusTests"/>: what is wrong in the same kinds of code is still reported.</summary>
public class EverydayMistakeTests
{
    private static readonly Lazy<TypeUniverse> Universe = new(() => new TypeUniverse(new AllHostApis()));

    [Theory]
    [InlineData("declare const v: string[] | number[]; v.push(1);", "TS2345")]
    [InlineData("declare const v: string[] | number[]; const n: null = v.map(x => x);", "TS2322")]
    [InlineData("declare const v: string[] | number[]; v.forEach(x => x.toFixed());", "TS2551")]
    [InlineData("type S = { on: true; data?: undefined } | { on: false; data: string }; function f({ on, data }: S) { return data.length; }", "TS18048")]
    [InlineData("type S = { on: true; data?: undefined } | { on: false; data: string }; declare function get(): S; const { on, data } = get(); if (on) data.length;", "TS")]
    [InlineData("function c() {} c.count = 0; const s: string = c.count;", "TS2322")]
    [InlineData("function c() {} c.count = 0; c.other;", "TS2339")]
    [InlineData("const c = () => 0; c.count = 0; const s: string = c.count;", "TS2322")]
    [InlineData("class S { all: number[] = []; add = (n: (typeof this.all)[number]) => this.all.push(n); } new S().add('x');", "TS2345")]
    [InlineData("const m = Map<string>;", "TS2635")]
    [InlineData("const M = Map<string, number>; new M().get(1);", "TS2345")]
    [InlineData("[[1], [[2]]].flat(2).map(x => x.toUpperCase());", "TS2339")]
    [InlineData("function* g() { const r: boolean = yield 1; const s: string = r; }", "TS2322")]
    [InlineData("interface I { name: string; go(): void } type M<T> = { [K in keyof T]: T[K] extends Function ? K : never }[keyof T]; const m: M<I>[] = ['name'];", "TS2322")]
    [InlineData("const t = <const T extends readonly unknown[]>(...a: T) => a; const b: 'b' = t('a')[0];", "TS2322")]
    [InlineData("type I = ['push', number] | ['pop']; declare const i: I; if (i[0] === 'push') { const s: string = i[1]; }", "TS2322")]
    [InlineData("class B<T> { constructor(public v?: T) {} } class Q<T> extends B<T> {} new Q<number, string>();", "TS2558")]
    [InlineData("class B<T> { constructor(public v: T) {} } class Q extends B<string> {} new Q(1);", "TS2345")]
    [InlineData("for (const d of Object.values(Object.getOwnPropertyDescriptors({ a: 1 }))) { const s: string = d.enumerable; }", "TS2322")]
    [InlineData("const m = { a: 1 }; declare const k: string; m[k];", "TS7053")]
    public void A_mistake_is_reported(string source, string code)
    {
        var codes = Check(source);

        Assert.Contains(codes, c => c.StartsWith(code, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("function f() {} f.a = f.b; f.b = f.a;")]
    [InlineData("function f() {} f.next = f.next + 1;")]
    [InlineData("const f = () => f.self; f.self = f;")]
    [InlineData("const f = () => 0; f.self = f(); f.again = f.self.again;")]
    public void Properties_that_ask_for_themselves_end(string source) => Check(source);

    private static List<string> Check(string source)
    {
        var files = new Dictionary<string, string> { ["main.ts"] = source + "\nexport {};\n" };
        var result = ProgramChecker.Check(Universe.Value, new Checking.InMemoryModuleSources(files, ".ts"), ["main.ts"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.DoesNotContain(result.Diagnostics, d => d.Diagnostic.Code == TypeScriptDiagnosticCodes.InternalCheckerError);
        return result.Diagnostics.Select(d => d.Diagnostic.Code).ToList();
    }

    private sealed class AllHostApis : TypeScriptExtension
    {
        public override HostApiSet HostApis => Enum.GetValues<HostApiSet>().Aggregate(HostApiSet.None, (a, b) => a | b);
    }
}
