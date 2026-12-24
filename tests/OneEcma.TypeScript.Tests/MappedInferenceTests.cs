namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class MappedInferenceTests
{
    private const string Declarations = "type V<T> = (x: unknown) => T; type Box<T> = { v: T }; declare const str: V<string>; declare const num: V<number>; declare function shape<T extends object>(s: { [K in keyof T]: V<T[K]> }): V<T>; declare function list<T>(item: V<T>): V<T[]>; declare function unbox<T>(s: { [K in keyof T]: Box<T[K]> }): T;\n";

    [Theory]
    [InlineData("const user = shape({ name: str, age: num, tags: list(str) }); const u = user(1); const a: string = u.name; const b: number = u.age; const t: string[] = u.tags;")]
    [InlineData("const u = unbox({ a: { v: 1 }, b: { v: 's' } }); const a: number = u.a; const b: string = u.b;")]
    [InlineData("declare function arrays<T>(s: { [K in keyof T]: T[K][] }): T; const r = arrays({ a: [1], b: ['x'] }); const a: number = r.a; const b: string = r.b;")]
    [InlineData("declare function thunks<T>(s: { [K in keyof T]: () => T[K] }): T; const n: number = thunks({ a: () => 1 }).a;")]
    [InlineData("declare function all<T extends unknown[]>(vs: { [K in keyof T]: Box<T[K]> }): T; declare const pair: [Box<number>, Box<string>]; const [a, b] = all(pair); const n: number = a; const s: string = b;")]
    public void The_wrapper_is_taken_off_each_property(string src) => C.Clean(Declarations + src);

    [Theory]
    [InlineData("const u = shape({ name: str })(1); const n: number = u.name;", "TS2322")]
    [InlineData("const u = unbox({ a: { v: 1 } }); const s: string = u.a;", "TS2322")]
    [InlineData("shape({ name: str })(1).other;", "TS2339")]
    [InlineData("unbox({ a: { v: 1 } }).b;", "TS2339")]
    public void Wrong_uses_are_still_reported(string src, string code) => C.Fails(Declarations + src, code, 2);
}
