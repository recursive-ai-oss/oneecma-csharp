namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class NestedGenericCallTests
{
    private const string Declarations = "type C<T> = (a: T, b: T) => number; declare function by<T, K extends keyof T>(k: K): C<T>; declare function then<T>(...c: C<T>[]): C<T>; declare function one<T>(c: C<T>): C<T>; declare function sort<T>(i: readonly T[], c: C<T>): T[]; declare const people: { name: string; age: number }[];\n";

    [Theory]
    [InlineData("sort(people, then(by('age'), by('name')));")]
    [InlineData("sort(people, one(by('age'))); sort(people, one(one(by('name'))));")]
    [InlineData("const c: C<{ age: number }> = one(by('age'));")]
    [InlineData("const c: C<{ age: number; name: string }> = then(by('age'), by('name'));")]
    [InlineData("declare function pair<T>(a: C<T>, b: C<T>): T; const n: number = pair((x: { n: number }, y: { n: number }) => 0, by('n')).n;")]
    public void The_expected_type_reaches_the_inner_call(string src) => C.Clean(Declarations + src);

    [Theory]
    [InlineData("sort(people, one(by('height')));", "TS2345")]
    [InlineData("sort(people, then(by('age'), by('height')));", "TS2345")]
    [InlineData("const c: C<{ age: number }> = one(by('name'));", "TS2345")]
    public void A_key_the_type_lacks_is_still_reported(string src, string code) => C.Fails(Declarations + src, code, 2);
}
