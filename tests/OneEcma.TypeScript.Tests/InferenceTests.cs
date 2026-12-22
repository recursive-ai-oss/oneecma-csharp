namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class EvolvingVariableTests
{
    [Theory]
    [InlineData("function f(c: boolean) { let x; if (c) x = 1; else x = 'a'; return x; }", "f", "(c: boolean) => string | number")]
    [InlineData("function f() { let x = null; x = 'a'; return x; }", "f", "() => string")]
    [InlineData("function f() { var x; x = 1; return x.toFixed(); }", "f", "() => string")]
    [InlineData("const a = []; a.push(1); a[1] = 2; const b = a;", "b", "number[]")]
    [InlineData("function f(xs: string[]) { const out = []; for (const x of xs) out.push(x.length); return out; }", "f", "(xs: string[]) => number[]")]
    [InlineData("function f(xs: string[]) { let last; for (const x of xs) { if (x) { last = x; continue; } } return last; }", "f", "(xs: string[]) => string | undefined")]
    [InlineData("function f() { const a = []; let i = 0; while (i < 3) { a[i] = i; i++; } return a.length; }", "f", "() => number")]
    public void Types_follow_assignments(string src, string name, string expected)
    {
        var type = C.TypeOf(src, name);
        Assert.Equal(expected.Split(" | ").Order(), type.Split(" | ").Order());
    }

    [Theory]
    [InlineData("let t; function start() { clearTimeout(t); t = setTimeout(() => {}, 1); }")]
    [InlineData("let x; x = 1; [1].map(() => x);")]
    [InlineData("function f() { let found; [1, 2].forEach(n => { found = n; }); if (found) { return found + 1; } return 0; }")]
    [InlineData("const out = []; [1].forEach(n => out.push(n));")]
    public void Ordinary_programs_are_accepted(string src)
    {
        var errors = C.Errors(src).Where(e => e.Code is not ("TS7005" or "TS7034" or "TS2304")).ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public void An_assigned_value_is_checked_where_it_is_used() =>
        C.Fails("let x;\nx = 'a';\nconst n: number = x;", "TS2322", 3);

    [Fact]
    public void A_function_cannot_see_a_variable_that_is_still_changing() =>
        C.Fails("let x;\nfunction f() { return x; }\nx = 1;", "TS7005", 2);

    [Fact]
    public void An_array_nothing_is_added_to_has_no_element_type() =>
        C.Fails("function f() {\n  const a = [];\n  return a;\n}", "TS7005", 3);
}
