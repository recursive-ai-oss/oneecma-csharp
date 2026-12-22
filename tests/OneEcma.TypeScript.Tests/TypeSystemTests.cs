namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class TypeSystemTests
{
    [Theory]
    [InlineData("type Elem<T> = T extends (infer U)[] ? U : never;\nconst e: Elem<string[]> = \"a\";")]
    [InlineData("type Ret<F> = F extends (...a: any[]) => infer R ? R : never;\nconst r: Ret<() => number> = 1;")]
    [InlineData("type Head<T> = T extends [infer H, ...infer R] ? H : never;\nconst h: Head<[1, 2, 3]> = 1;")]
    [InlineData("type U2I<U> = (U extends any ? (k: U) => void : never) extends (k: infer I) => void ? I : never;\nconst u: U2I<{ a: 1 } | { b: 2 }> = { a: 1, b: 2 };")]
    [InlineData("type Trim<S extends string> = S extends ` ${infer R}` ? Trim<R> : S extends `${infer R} ` ? Trim<R> : S;\nconst t: Trim<\"  hi  \"> = \"hi\";")]
    [InlineData("type Join<T extends string[]> = T extends [infer F extends string, ...infer R extends string[]] ? R[\"length\"] extends 0 ? F : `${F}.${Join<R>}` : \"\";\nconst j: Join<[\"a\", \"b\", \"c\"]> = \"a.b.c\";")]
    [InlineData("type Ev = `on${Capitalize<\"click\" | \"focus\">}`;\nconst e: Ev = \"onFocus\";")]
    [InlineData("type Id = `id-${number}`;\nconst i: Id = \"id-42\";\nconst s: string = i;")]
    [InlineData("type Getters<T> = { [K in keyof T as `get${Capitalize<K & string>}`]: () => T[K] };\nconst g: Getters<{ name: string; age: number }> = { getName: () => \"\", getAge: () => 1 };")]
    [InlineData("type E = { kind: \"a\"; a: 1 } | { kind: \"b\"; b: 2 };\ntype H = { [V in E as V[\"kind\"]]: (e: V) => number };\nconst h: H = { a: e => e.a, b: e => e.b };")]
    [InlineData("const d: { [k in \"a\" | (string & {})]?: string } = { a: \"x\", zz: \"y\" };\nconst s: string | undefined = d.a;")]
    [InlineData("interface O { x: number; y: string }\nfunction g<K extends keyof O>(o: O, k: K) { const v: number | string = o[k]; const w: O[K] = o[k]; const u: \"x\" | \"y\" = k; }")]
    [InlineData("function h<T extends Record<string, number>>(t: T, k: keyof T) { const n: number = t[k]; }")]
    [InlineData("function f<T extends object, K extends keyof T>(t: T, k: K, ro: Readonly<T>) { const a: Partial<T> = t; const b: T = ro; const c: Readonly<T> = t; const d: Pick<T, K> = t; const e: keyof T = k; }")]
    [InlineData("function f<T extends string | undefined>(t: T) { const s: string | undefined = t; }")]
    [InlineData("function f<T>(v: T extends string ? number : boolean) { const q: number | boolean = v; }")]
    [InlineData("function f<T extends any[]>(...args: T): T { return args; }\nconst t: [number, string] = f(1, \"a\");")]
    [InlineData("function cur<A extends any[], R>(fn: (...args: A) => R): (...args: A) => R { return (...a) => fn(...a); }\nconst c = cur((x: number, y: string) => x);\nconst n: number = c(1, \"2\");")]
    [InlineData("function cc<T extends unknown[], U extends unknown[]>(a: [...T], b: [...U]): [...T, ...U] { return [...a, ...b]; }\nconst x: [number, string] = cc([1], [\"s\"]);")]
    [InlineData("function tail<T extends unknown[]>(x: [number, ...T]): T { const [, ...r] = x; return r; }\nconst t: [string, boolean] = tail([1, \"a\", true]);")]
    [InlineData("type S<T extends any[]> = (...p: T) => void;\nclass Em<T extends any[] = []> { subs: S<T>[] = []; on(...h: S<T>[] | S<T>[][]) { } trigger(...p: T) { for (const s of this.subs) s(...p); } }")]
    [InlineData("const enum K { A, B }\ninterface S { type: K.A }\nconst s: S = { type: K.A };")]
    [InlineData("type Deep<T> = { readonly [K in keyof T]: T[K] extends object ? Deep<T[K]> : T[K] };\nfunction f(x: Deep<{ a: { b: number[] } }>) { const n: number | undefined = x.a.b[0]; }")]
    [InlineData("function Z<B extends new (...args: any[]) => {}>(Base: B) { return class extends Base { z = 1 }; }\nclass P { n = 2 }\nconst q = new (Z(P))(); const a: number = q.z + q.n;")]
    [InlineData("let f: (...args: any[]) => void = (a: never) => {};")]
    [InlineData("type Flat<T> = { [k in keyof T]: T[k] };\ninterface B { code: string; path: string }\ninterface Big extends B { code: \"big\"; inclusive: boolean }\ntype Raw<T extends B> = T extends any ? R<T> : never;\nfunction f(i: Raw<Big>) { if (i.code === \"big\") { const b: boolean = i.inclusive; const p: string | undefined = i.path; } }\ntype R<T extends B> = Flat<Omit<T, \"path\"> & Partial<Pick<T, \"path\">> & Record<string, unknown>>;")]
    public void Accepted(string source) => C.Clean(source);

    [Theory]
    [InlineData("type Elem<T> = T extends (infer U)[] ? U : never;\nconst e: Elem<number[]> = \"a\";", "TS2322", 2)]
    [InlineData("type Trim<S extends string> = S extends ` ${infer R}` ? Trim<R> : S;\nconst t: Trim<\"  hi\"> = \"ho\";", "TS2322", 2)]
    [InlineData("type Id = `id-${number}`;\nconst i: Id = \"id-x\";", "TS2322", 2)]
    [InlineData("type G<T> = { [K in keyof T as `get${K & string}`]: () => T[K] };\nconst g: G<{ a: string }> = { geta: () => 1 };", "TS2322", 2)]
    [InlineData("function f<A extends any[]>(fn: (...a: A) => void, ...a: A) { }\nf((x: number) => {}, \"a\");", "TS2345", 2)]
    [InlineData("type Inf<T> = T extends string ? Inf<`${T}x`> : T;\nconst i: Inf<\"a\"> = 1;", "TS2589", 1)]
    [InlineData("type D = 0|1|2|3|4|5|6|7|8|9;\ntype Big = `${D}${D}${D}${D}${D}${D}`;", "TS2590", 2)]
    public void Rejected(string source, string code, int line) => C.Fails(source, code, line);
}
