namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Programs next to the ones the checker learned to accept, which are still wrong.</summary>
public class AcceptanceLimitTests
{
    [Theory]
    // a narrowing does not reach a callback when something assigns the variable later, or from another function
    [InlineData("function f(x: string | null) { if (x === null) return; const g = () => x.length; x = null; return g; }", "TS18047")]
    [InlineData("function f(x: string | null) { if (x === null) return; const g = () => x.length; const h = () => { x = null; }; return [g, h]; }", "TS18047")]
    [InlineData("function f(x: string | null) { if (x === null) return; function g() { return x.length; } return g; }", "TS18047")]
    // a test that can fail for a value of the narrowed type is no type guard
    [InlineData("const xs = [1, 0, null]; const ys: number[] = xs.filter(x => !!x && x > 0);", "TS2322")]
    [InlineData("declare const ps: (string | number)[]; if (ps.every(p => !!p)) ps.forEach(p => p.trim());", "TS2339")]
    [InlineData("const xs = ['a', 1, null]; const ys: string[] = xs.filter(x => x !== null);", "TS2322")]
    // only literals of one kind make a union
    [InlineData("function l<T extends { length: number }>(a: T, b: T): T { return a; } l('a', [1]);", "TS2345")]
    [InlineData("function same<T>(a: T, b: T) {} same(1, 'a');", "TS2345")]
    [InlineData("function f<T extends string>(a: T, b: NoInfer<T>) {} f('a', 'b');", "TS2345")]
    [InlineData("function box<T>(v: T) { return { v }; } const a: { v: 'x' | 'y' } = box('z');", "TS2322")]
    [InlineData("const m: Iterable<'a'> = ['b'];", "TS2322")]
    // spreads, destructuring and object literals in arrays keep what may be missing
    [InlineData("function f<T>(x: T) { const y: string = { ...x, id: 1 }; }", "TS2322")]
    [InlineData("interface U { a: number } declare const p: Partial<U>; const v: U = { ...p };", "TS2322")]
    [InlineData("const [a, s] = Math.random() ? [1, 'x'] : [2, 'y']; a.toUpperCase();", "TS2339")]
    [InlineData("const a = [{ id: 1 }, { id: 2, tags: ['a'] }]; a[0]!.tags.join();", "TS18048")]
    [InlineData("declare const q: string[] | undefined; const [a] = q;", "TS2488")]
    // what is narrowed or inferred is still checked
    [InlineData("declare const c: boolean; let v: 'a' | 'b' | 'c' = c ? 'a' : 'b'; if (v === 'c') {}", "TS2367")]
    [InlineData("let found = null; for (const x of [1]) if (x) found = { n: x }; found.n;", "TS18047")]
    [InlineData("enum C { R, G } declare const c: C; const n: number = C[c];", "TS2322")]
    [InlineData("declare function ad<T>(v: T): asserts v is NonNullable<T>; declare const b: { n: number } | undefined; b.n; ad(b); b.n;", "TS18048")]
    [InlineData("const f = (n: number): number => [1].map(x => f('a'))[0]!;", "TS2345")]
    public void Is_still_reported(string source, string code) => C.Fails(source, code, 1);
}
