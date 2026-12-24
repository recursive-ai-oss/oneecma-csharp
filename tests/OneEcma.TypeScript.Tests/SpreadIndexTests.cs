namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class SpreadIndexTests
{
    private const string Declarations = "declare const r: Record<string, number>; declare const s: { [k: string]: string }; declare const o: { a: boolean }; declare const k: string;\n";

    [Theory]
    [InlineData("let c: Record<string, number> = { a: 1 }; c = { ...c, ...r }; const n: number | undefined = { ...r }.zzz;")]
    [InlineData("const y = { ...r }; y.anything = 1; const n: number = y.other;")]
    [InlineData("const z = { ...r, ...s }; const v: string | number = z.q;")]
    [InlineData("declare const u: Record<string, number> | undefined; declare const c: boolean; const a: number = { ...u }.x; const b: number = { ...(c ? r : {}) }.x;")]
    [InlineData("const z = { ...r, [k]: 2 }; const n: number = z.q;")]
    [InlineData("declare const n: { [i: number]: string }; const t: string = { ...n }[3];")]
    public void A_spread_map_is_still_a_map(string src) => C.Clean(Declarations + src);

    [Theory]
    [InlineData("const y = { ...r, due: 1 }; y.other;", "TS2339")]
    [InlineData("const w = { q: 1, ...r }; w.anything;", "TS2339")]
    [InlineData("const w = { ...r, ...o }; w.anything;", "TS2339")]
    [InlineData("const w = { ...o, [k]: 1 }; const v: null = w;", "TS2322")]
    [InlineData("const w: Record<string, string> = { ...r };", "TS2322")]
    [InlineData("const n: string = { ...r }.q;", "TS2322")]
    public void Named_properties_and_value_types_are_still_checked(string src, string code) => C.Fails(Declarations + src, code, 2);
}
