namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class TupleUnionTests
{
    [Theory]
    [InlineData("const rows = [['a', 1], ['b', 2], ['c', 0]] as const; declare function f(n: number, s: 'a' | 'b' | 'c'): void; for (const [s, n] of rows) f(n, s);")]
    [InlineData("const rows = [['a', 1], ['b', 2]] as const; declare function f(n: number, s: string): void; rows.forEach(([s, n]) => f(n, s)); for (const r of rows) { const [s, n] = r; f(n, s); }")]
    [InlineData("declare const u: ['a', number] | ['b', string]; const [k, v] = u; const k2: 'a' | 'b' = k; const v2: number | string = v;")]
    [InlineData("declare const o: [number, string?] | [boolean]; const [a, b] = o; const x: number | boolean = a; const y: string | undefined = b;")]
    [InlineData("declare const a: [string, number] | number[]; const [p, q] = a; const x: string | number = p; const y: number = q;")]
    [InlineData("declare const t: ['a', 1] | ['b', 2]; let k: string; let n: number; [k, n] = t;")]
    public void Each_position_has_its_own_type(string src) => C.Clean(src);

    [Theory]
    [InlineData("declare const u: [string] | [string, number];\nconst [a, b] = u;\nconst n: number = b;", "TS2322", 3)]
    [InlineData("declare const x: [string, number] | [number, string];\nconst [e, f] = x;\nconst s: string = e;", "TS2322", 3)]
    [InlineData("declare const y: [1] | [2];\nconst [g, h] = y;", "TS2339", 2)]
    [InlineData("declare const q: [string, number, boolean] | [number, string];\nconst [r, ...s] = q;\nconst t: [number] = s;", "TS2322", 3)]
    [InlineData("declare const x: [string, number] | [number, string];\nlet m: string, n: number;\n[m, n] = x;", "TS2322", 3)]
    [InlineData("declare const z: [string, number] | undefined;\nconst [i] = z;", "TS2488", 2)]
    public void Wrong_uses_are_still_reported(string src, string code, int line) => C.Fails(src, code, line);
}
