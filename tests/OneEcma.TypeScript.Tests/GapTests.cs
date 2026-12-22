namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class GapTests
{
    [Theory]
    // a type parameter is assignable to the union that constrains it
    [InlineData("type In<T> = PromiseLike<T> | ArrayLike<T>;\nfunction f<R extends In<any>>(r: R) { const x: In<any> = r; return x; }")]
    [InlineData("type In<T> = Iterable<T> | PromiseLike<T> | ArrayLike<T>;\nfunction g<T>(x: In<T>) {}\nfunction f<R extends In<any>>(r: R) { g(r); const x: In<unknown> = r; return x; }")]
    // spreading a rest parameter typed by a type parameter
    [InlineData("function f<T extends unknown[]>(callback: (...a: T) => void) { return (...args: T) => callback(...args); }")]
    [InlineData("function f<T extends any[]>(callback: (...a: T) => number) { return function (this: unknown, ...args: T): number { return callback(...args) + callback.apply(this, args); }; }")]
    [InlineData("class E<T extends unknown[]> { fns: ((...a: T) => void)[] = []; emit(...args: T) { for (const f of this.fns) f(...args); } }")]
    // unique symbols name members
    [InlineData("declare const DRAFT: unique symbol;\ninterface S { [DRAFT]: number }\nfunction f(s: S): number { return s[DRAFT]; }")]
    [InlineData("const K: unique symbol = Symbol();\nclass C { [K] = 1 }\nconst n: number = new C()[K];")]
    [InlineData("const K: unique symbol = Symbol.for('k');\ntype T = { [K]?: string };\nfunction f(t: T) { const s: string | undefined = t[K]; return s; }")]
    [InlineData("const K: unique symbol = Symbol();\nfunction f(o: { [key: symbol]: number }): number { return o[K]; }")]
    [InlineData("const K: unique symbol = Symbol();\nfunction f(z: { [K]: number }) { const x: { [key: string]: string } = z; return x; }")]
    // nothing is left after every case is handled
    [InlineData("type A = 'a' | 'b';\nfunction f(x: A) { switch (x) { case 'a': return 1; case 'b': return 2; } const n: never = x; return n; }")]
    [InlineData("type A = 'a' | 'b';\nfunction f(x: A) { if (x === 'a') { return 1; } else if (x === 'b') { return 2; } const n: never = x; return n; }")]
    [InlineData("type S = { k: 'a'; a: number } | { k: 'b'; b: number };\nfunction bad(x: never): never { throw x; }\nfunction f(s: S) { switch (s.k) { case 'a': return s.a; case 'b': return s.b; default: return bad(s); } }")]
    [InlineData("type S = { k: 'a'; a: number } | { k: 'b'; b: number };\nfunction f(s: S) { if (s.k === 'a') return s.a; if (s.k === 'b') return s.b; const n: never = s; return n; }")]
    [InlineData("enum E { X, Y }\nfunction f(e: E) { switch (e) { case E.X: return 1; case E.Y: return 2; } const n: never = e; return n; }")]
    [InlineData("function f(x: boolean) { if (x === true) return 1; if (x === false) return 0; const n: never = x; return n; }")]
    [InlineData("function f(x: string | number) { if (typeof x === 'string') return 1; if (typeof x === 'number') return 2; const n: never = x; return n; }")]
    // declarations of one name that merge
    [InlineData("interface A { x: number; m(): string }\nclass A { y = 1 }\nconst a = new A();\nconst n: number = a.x + a.y;\nconst s: string = a.m();")]
    [InlineData("class A { y = 1 }\ninterface A { x: number }\nconst n: number = new A().x;")]
    [InlineData("class Box<T> { v!: T }\ninterface Box<T> { get(): T }\ndeclare const b: Box<number>;\nconst n: number = b.get() + b.v;")]
    [InlineData("interface N { name: string }\ninterface A extends N {}\nclass A {}\nconst s: string = new A().name;")]
    [InlineData("enum E { A }\nenum E { B = 1 }\nconst e: E = E.B;\nconst n: number = E.A + e;")]
    [InlineData("enum E { A = 2 }\nenum E { B = A + 1 }\nconst n: number = E.B;")]
    // interactions between the pieces
    [InlineData("const v: boolean = true;\nconst a: 'verify' | 'write' = v ? `verify` : `write`;")]
    [InlineData("o?.x;\ndeclare const o: { x: number } | undefined;")]
    [InlineData("class P { #x = 1; m(): number { return new C().#x; } }\nclass C extends P { #x = 'c'; }")]
    // library names
    [InlineData("const h: ProxyHandler<{ a: number }> = { get(t) { return t.a; } };\nconst p = new Proxy({ a: 1 }, h);\nconst k: WeakKey = {};")]
    [InlineData("declare const P: PromiseConstructorLike;\nconst p: PromiseLike<number> = new P<number>(resolve => resolve(1));\nconst q: PromiseConstructorLike = Promise;")]
    public void Accepted(string source) => C.Clean(source);

    [Theory]
    [InlineData("type In = string[] | number;\nfunction f<R extends In | boolean>(r: R) {\n  const x: In = r;\n}", "TS2322", 3)]
    [InlineData("const K: unique symbol = Symbol();\nclass C { [K] = 1 }\nconst s: string = new C()[K];", "TS2322", 3)]
    [InlineData("type A = 'a' | 'b' | 'c';\nfunction f(x: A) { switch (x) { case 'a': return 1; case 'b': return 2; }\n  const n: never = x; }", "TS2322", 3)]
    [InlineData("class A {}\ninterface A { x: number }\nconst s: string = new A().x;", "TS2322", 3)]
    [InlineData("enum E { A }\nenum E { B }", "TS2432", 2)]
    [InlineData("class A {}\nclass A {}", "TS2300", 2)]
    [InlineData("function f<T>(p: Partial<T>) {\n  const r: Readonly<T> = p;\n}", "TS2322", 2)]
    [InlineData("type T2<K extends 'x' | 'y'> = {\n  x: T2<K>[K];\n  y: number;\n}\ndeclare let x2: T2<'x'>;\nlet v = x2.x;", "TS2502", 2)]
    public void Rejected(string source, string code, int line) => C.Fails(source, code, line);

    [Fact]
    public void An_enum_written_in_parts_runs_as_one_object()
    {
        var result = new TypeScriptRunner().RunScript("enum E { A = 2 }\nenum E { B = A + 1, C }\n[E.A, E.B, E.C, E[2], E[4]].join()", "parts.ts", TestContext.Current.CancellationToken);
        Assert.Equal("2,3,4,A,C", result.Value.AsString);
    }
}

public class VoidCallTests
{
    [Theory]
    [InlineData("let open: () => void = () => {};\nnew Promise<void>(r => { open = r; });\nopen();")]
    [InlineData("new Promise<void>(r => { const f = () => r(); f(); });")]
    [InlineData("function f(a: number, b: void) {}\nf(1);")]
    [InlineData("function f(a: number, b: string | void, c?: number) {}\nf(1);")]
    [InlineData("class Box<T> { set(v: T): void {} }\nnew Box<void>().set();")]
    public void A_trailing_void_parameter_may_be_left_out(string source) => C.Clean(source);

    [Fact]
    public void A_rest_parameter_may_be_inferred() => C.Clean("type Args<F> = F extends (...args: infer A) => unknown ? A : never;\nconst a: Args<(x: number) => void> = [1];");

    [Theory]
    [InlineData("function f(a: void, b: number) {}\nf();", "TS2554", 2)]
    [InlineData("function f(a: number) {}\nf();", "TS2554", 2)]
    [InlineData("let open: () => void = () => {};\nconst g: (n: number) => void = n => {};\nopen = g;", "TS2322", 3)]
    public void Other_parameters_may_not(string source, string code, int line) => C.Fails(source, code, line);
}
