namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>A generic declaration may name itself where it says what its type parameters accept.</summary>
public class SelfConstraintTests
{
    [Theory]
    [InlineData("interface N<T extends N<T> = any> { parent?: T; kids: T[] } interface E extends N<E> { tag: string }\ndeclare const e: E; const s: string = e.kids[0].tag; const n: number = e.parent!.kids.length; const a: N = e;")]
    [InlineData("interface M<T extends M<any> = M<any>> { next?: T } interface F extends M<F> { f: 1 }\ndeclare const f: F; const one: 1 = f.next!.next!.f;")]
    [InlineData("class C<T extends C<T> = any> { up?: T; down: T[] = []; } class D extends C<D> { d = 1 }\nconst d: number = new D().down[0].up!.d; const c: C = new D();")]
    [InlineData("interface A<T extends B<any> = any> { b?: T } interface B<T extends A<any> = any> { a?: T }\nconst a: A = { b: { a: {} } };")]
    [InlineData("interface Cm<T extends Cm<T>> { cmp(o: T): number } class V implements Cm<V> { cmp(o: V) { return 0 } } let c: Cm<V>;")]
    [InlineData("interface N<T extends N<T>> { v?: T } interface E extends N<E> { e: 1 } let a: N<E>; let b: N<{ v?: any }>; let c: N<any>; let d: N<never>;")]
    [InlineData("interface W<T> { x?: T } interface F<T extends W<T>> {} let a: F<Object>;")]
    [InlineData("type T<U extends T<any> = any> = { k?: U }; const t: T<T> = { k: {} };")]
    [InlineData("interface W { w?: number } interface M<T extends W> { next?: T } interface F extends W, M<F> { z: 1 }\ndeclare const g: F; const z: 1 = g.next!.next!.z;")]
    public void Is_accepted(string source) => C.Clean(source);

    [Fact]
    public void Arguments_of_a_base_are_still_checked() =>
        C.Fails("interface M<T extends string> { next?: T } interface F extends M<number> { z: 1 }\ndeclare const h: F; h.z;", "TS2344", 1);

    [Theory]
    [InlineData("interface N<T extends N<T>> { v: T }\nlet b: N<number>;", "TS2344", 2)]
    [InlineData("interface R<T extends Record<keyof T, string>> { r: T }\nlet b: R<{ a: number }>;", "TS2344", 2)]
    [InlineData("interface Cm<T extends Cm<T>> { cmp(o: T): number }\nclass U { cmp(o: string) { return 0 } } let c: Cm<U>;", "TS2344", 2)]
    [InlineData("class L<T extends L<T>['a'] = any> { a!: T }", "TS2313", 1)]
    [InlineData("interface L<T extends L<T>['a'] = any> { a: T }", "TS2313", 1)]
    [InlineData("function f<T extends U, U extends T>(a: T) { }", "TS2313", 1)]
    [InlineData("interface N<T extends N<T>> { v?: T }\nlet b: N<string>;", "TS2559", 2)]
    [InlineData("interface I<T extends I<I<T>> = any> { p?: T }\nlet x: I<number>;", "TS2559", 2)]
    public void What_does_not_satisfy_such_a_constraint_is_reported(string source, string code, int line) => C.Fails(source, code, line);

    [Theory]
    [InlineData("function f(r: Record<string, number>) { const c = { ...r }; return c.zz + 1 }")]
    [InlineData("function f(t: ['a', number] | ['b', string]) { const [k, v] = t; return k + v }")]
    public void Spread_records_and_destructured_unions_of_tuples_keep_their_types(string source) => C.Clean(source);
}
